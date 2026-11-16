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
    public class DistortionFixesTests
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

        //F9: DistortionStageModel inherits DrawStageModel.DestroyResources, so its two internal render targets and its pixel-size
        //uniform buffer/resource set are never released when the stage is destroyed
        [Fact]
        public void F9_DestroyingDistortionStage_ReleasesItsSurfacesAndUniform()
        {
            using var c = new ReviewComponents();
            var surfaces = Substitute.For<IGpuSurfaceManager>();
            ulong next = 100;
            surfaces.CreateRenderSurface(Arg.Any<bool>(), Arg.Any<uint>(), Arg.Any<uint>(), Arg.Any<PixelFormat>(), Arg.Any<bool>(),
                                         Arg.Any<bool>(), Arg.Any<bool>(), Arg.Any<SamplerType>(), Arg.Any<uint>())
                    .Returns(_ => { var r = Substitute.For<IRenderTarget>(); r.Id.Returns(next++); return r; });

            var before = c.Collected().Count;
            IRenderStageModel model = new DistortionStageModel(Substitute.For<IDrawQueueGroup>(), Substitute.For<IDrawStageBatcher>(), c, surfaces, 64, 64);
            c.Gd.WaitForIdle();
            model.DestroyResources();

            var destroyed = surfaces.ReceivedCalls().Where(x => x.GetMethodInfo().Name == "DestroySurface").Select(x => (ulong)x.GetArguments()[0]).ToList();
            var undisposed = c.Collected().Skip(before).Where(o => !ReviewComponents.IsDisposed(o)).Select(o => o.GetType().Name).ToList();

            Assert.True(destroyed.Contains(100UL) && destroyed.Contains(101UL) && undisposed.Count == 0,
                        $"surfaces destroyed: [{string.Join(",", destroyed)}] (expected 100,101); undisposed GPU objects: [{string.Join(", ", undisposed)}]");
        }

        // G7: DistortionStageModel creates two internal render surfaces, a uniform buffer and a resource set,
        // but does not override DestroyResources (DrawStageModel's is not virtual and only frees the draw
        // buffers). Destroying a distortion stage leaks both surfaces (Bloom/Blur models destroy theirs).
        [Fact]
        public void G7_DistortionStageModel_DestroyResources_DestroysInternalSurfaces()
        {
            var surfaces = Substitute.For<IGpuSurfaceManager>();
            var heightTarget = Substitute.For<IRenderTarget>();
            heightTarget.Id.Returns(71UL);
            var shiftTarget = Substitute.For<IRenderTarget>();
            shiftTarget.Id.Returns(72UL);
            surfaces.CreateRenderSurface(default, default, default, default, default, default, default, default, default)
                    .ReturnsForAnyArgs(heightTarget, shiftTarget);

            var model = new DistortionStageModel(Substitute.For<IDrawQueueGroup>(), Substitute.For<IDrawStageBatcher>(),
                                                 Substitute.For<ISystemComponents>(), surfaces, 64, 64);

            model.DestroyResources();

            surfaces.Received().DestroySurface(71UL);
            surfaces.Received().DestroySurface(72UL);
        }

        // P5-05: DistortionTextureGenerator.ConcentricSinusoidalRgba (DistortionTextureGenerator.cs:33)
        // writes alpha 0.2 under the comment "Alpha 1 so we can review it in normal draw pipeline".
        [Fact]
        public void P5_05_ConcentricSinusoidalRgba_IsOpaque()
        {
            var surfaces = Substitute.For<IGpuSurfaceManager>();
            RgbaByte[] captured = null;
            surfaces.CreateRgbaTextureFromPixelData(Arg.Any<uint>(), Arg.Any<uint>(), Arg.Do<RgbaByte[]>(d => captured = d),
                                                    Arg.Any<SamplerType>(), Arg.Any<bool>(), Arg.Any<bool>());
            var generator = new DistortionTextureGenerator(surfaces);

            generator.ConcentricSinusoidalRgba(8, 8, 4, false, false);

            Assert.NotNull(captured);
            Assert.All(captured, p => Assert.Equal(255, p.A));
        }

        // P3 F21: DistortionCollection.Add (DistortionCollection.cs:34) takes any duration; a looping item with
        // durationInSeconds <= 0 makes Update spin forever (:148, :154: while (TimeCount > Duration) TimeCount -= Duration).
        [Theory]
        [InlineData(LifeCycle.LoopLinear, 0.0f)]
        [InlineData(LifeCycle.LoopReverse, -1.0f)]
        [InlineData(LifeCycle.Single, 0.0f)]
        public void T03_DistortionCollection_Add_NonPositiveDuration_Throws(LifeCycle cycle, float duration)
        {
            var collection = new DistortionCollection(4);

            Assert.Throws<Yak2DException>(() =>
                collection.Add(cycle, CoordinateSpace.Screen, duration, null,
                               Vector2.Zero, Vector2.Zero, Vector2.One, Vector2.One, 1, 1, 0, 0));
        }
    }
}
