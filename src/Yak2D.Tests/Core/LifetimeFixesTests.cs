using System;
using System.Collections;
using System.Collections.Generic;
using System.Linq;
using System.Numerics;
using System.Reflection;
using NeoVeldrid;
using NeoVeldrid.Utilities;
using NSubstitute;
using Xunit;
using Yak2D.Core;
using Yak2D.Graphics;
using Yak2D.Internal;
using Yak2D.Surface;
using Yak2D.Tests.ManualFakes;

namespace Yak2D.Tests
{
    public class LifetimeFixesTests
    {
    //Deep review pass 2 (GPU lifetime / disposal / threading), master 263ffec.
    //Every test here asserts the CORRECT behaviour, so a failure is the proof of the finding.
    //Real Vulkan device (FakeGraphicsDevice) + the production VeldridFactory over a DisposeCollectorResourceFactory.
    public class ReviewComponents : ISystemComponents, IDisposable
    {
        public FakeGraphicsDevice FakeDevice { get; }
        public GraphicsDevice Gd => FakeDevice.Device;
        public VeldridFactory VFactory { get; }

        public ReviewComponents()
        {
            FakeDevice = new FakeGraphicsDevice();
            VFactory = new VeldridFactory(new DisposeCollectorResourceFactory(Gd.ResourceFactory));
        }

        public IWindow Window => throw new NotImplementedException();
        public IDevice Device => FakeDevice;
        public IFactory Factory => VFactory;
        public bool CurrentlyReinitialisingDevices => false;
        public GraphicsApi GraphicsApi => GraphicsApi.Vulkan;
        public TexturePixelFormat SwapChainFramebufferPixelFormat => TexturePixelFormat.B8_G8_R8_A8_UNorm;
        public Yak2D.Internal.TextureSampleCount SwapChainFramebufferSampleCount => Yak2D.Internal.TextureSampleCount.X1;
        public bool IsGraphicsApiSupported(GraphicsApi api) => true;
        public void RecreateDeviceAndReinitialiseAllResources(Action a) { }
        public void SetGraphicsApi(GraphicsApi api, Action a) { }
        public void ReleaseResources() => Dispose();

        private bool _disposed;
        public void Dispose()
        {
            if (_disposed) return;
            _disposed = true;
            Gd.WaitForIdle();
            VFactory.DisposeAll();
            FakeDevice.Dispose();
        }

        //The DisposeCollector's private list: every resource ever created through the factory
        public List<IDisposable> Collected()
        {
            var collector = VFactory.RawFactory.DisposeCollector;
            var f = typeof(DisposeCollector).GetField("_disposables", BindingFlags.NonPublic | BindingFlags.Instance);
            return ((IEnumerable)f.GetValue(collector)).Cast<IDisposable>().ToList();
        }

        public static bool IsDisposed(object o)
        {
            var p = o.GetType().GetProperty("IsDisposed", BindingFlags.Public | BindingFlags.Instance);
            return p != null && (bool)p.GetValue(o);
        }
    }

        private static byte[] EmbeddedSpirv(string name)
        {
            var assembly = typeof(Yak2D.Graphics.ShaderPackage).Assembly;
            var resource = assembly.GetManifestResourceNames().Single(n => n.EndsWith(".Vulkan." + name + ".spv"));
            using var stream = assembly.GetManifestResourceStream(resource);
            using var ms = new System.IO.MemoryStream();
            stream.CopyTo(ms);
            return ms.ToArray();
        }

        private static (RenderStageManager manager, ISimpleCollection<IRenderStageModel> stages) StageManager()
        {
            var manager = new RenderStageManager(Substitute.For<IFrameworkMessenger>(), Substitute.For<IIdGenerator>(),
                                                 Substitute.For<ISystemComponents>(), Substitute.For<IRenderStageModelFactory>(),
                                                 new SimpleDictionaryCollectionFactory(Substitute.For<IFrameworkMessenger>()));
            var stages = (ISimpleCollection<IRenderStageModel>)typeof(RenderStageManager)
                .GetField("_renderStageCollection", BindingFlags.NonPublic | BindingFlags.Instance).GetValue(manager);
            return (manager, stages);
        }

        // P2 F11: CreateShaderCompileFromSpirv (VeldridFactory.cs:50-62) compiles a dummy partner stage, returns
        // the shader it was asked for and drops the other one undisposed.
        [Fact]
        public void T07_CreateShaderCompileFromSpirv_DisposesTheDummyPartnerShader()
        {
            using var c = new ReviewComponents();
            var before = c.Collected().Count;

            var shader = c.VFactory.CreateShaderCompileFromSpirv(
                new ShaderDescription(ShaderStages.Vertex, EmbeddedSpirv("Vertex2D"), "main"));

            var undisposed = c.Collected().Skip(before).Where(o => !ReviewComponents.IsDisposed(o)).ToList();
            Assert.Single(undisposed);
            Assert.Same(shader, undisposed[0]);
        }

        // P2 F3: the collector must not keep growing as resources are created and disposed. Create and dispose
        // 2000 buffers; afterwards the collector may hold only a bounded number of entries (the prune runs at a
        // doubling threshold starting at 256, so at most 512 can be waiting), plus PruneDisposed() empties it.
        [Fact]
        public void T07_DisposeCollector_StaysBoundedWhenResourcesAreCreatedAndDisposed()
        {
            using var c = new ReviewComponents();
            var before = c.Collected().Count;
            for (var n = 0; n < 2000; n++)
            {
                var b = c.VFactory.CreateBuffer(new BufferDescription(16, BufferUsage.UniformBuffer));
                b.Dispose();
            }

            Assert.True(c.Collected().Count - before <= 512, $"collector holds {c.Collected().Count - before} entries");

            c.VFactory.PruneDisposed();
            Assert.Equal(before, c.Collected().Count);
        }

        [Fact]
        public void T07_PruneDisposed_KeepsLiveResources()
        {
            using var c = new ReviewComponents();
            var live = c.VFactory.CreateBuffer(new BufferDescription(16, BufferUsage.UniformBuffer));
            var dead = c.VFactory.CreateBuffer(new BufferDescription(16, BufferUsage.UniformBuffer));
            dead.Dispose();

            c.VFactory.PruneDisposed();

            Assert.Contains(live, c.Collected());
            Assert.DoesNotContain(dead, c.Collected());
            c.VFactory.DisposeAll();
            Assert.True(live.IsDisposed);
        }

        // P1 N6 / P2 F12(3): DestroyAllStages(haveResourcesAlreadyBeenDisposed: true) stores the flag
        // (RenderStageManager.cs:75-83) but ProcessPendingDestruction (:87-120) never reads it, so ReInitialise
        // and Shutdown run every stage's DestroyResources against a device that is already gone.
        [Fact]
        public void T07_ReInitialise_RemovesStagesWithoutCallingDestroyResources()
        {
            var (manager, stages) = StageManager();
            var model = Substitute.For<IRenderStageModel>();
            stages.Add(5UL, model);

            manager.ReInitialise();

            model.DidNotReceive().DestroyResources();
            Assert.False(stages.Contains(5UL));
        }

        [Fact]
        public void T07_DestroyStage_StillCallsDestroyResources()
        {
            var (manager, stages) = StageManager();
            var model = Substitute.For<IRenderStageModel>();
            stages.Add(6UL, model);

            manager.DestroyStage(6UL);
            manager.ProcessPendingDestruction();

            model.Received(1).DestroyResources();
        }

        // P2 F12(1): GraphicsResourceReinitialiser.ReInitialise (GraphicsResourceReinitialiser.cs:84) only queues
        // camera destruction, so draws before the next frame end bind camera sets from the disposed device.
        [Fact]
        public void T07_GraphicsReInitialise_DestroysCamerasStraightAway()
        {
            var ctor = typeof(GraphicsResourceReinitialiser).GetConstructors().Single();
            var cameras = Substitute.For<ICameraManager>();
            var args = ctor.GetParameters()
                           .Select(p => p.ParameterType == typeof(ICameraManager) ? cameras : Substitute.For(new[] { p.ParameterType }, null))
                           .ToArray();
            var reinitialiser = (GraphicsResourceReinitialiser)ctor.Invoke(args);

            reinitialiser.ReInitialise();

            Received.InOrder(() =>
            {
                cameras.DestroyAllCameras();
                cameras.ProcessPendingDestruction();
            });
        }
    }
}
