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
using Yak2D.Utility;

namespace Yak2D.Tests
{
    public class SurfaceFixesTests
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

        private static GpuSurfaceFactory SurfaceFactory(ReviewComponents c) =>
            new GpuSurfaceFactory(Substitute.For<IFrameworkMessenger>(), c);

        //F1: the depth texture made for a render target is stored nowhere and never disposed on surface destruction
        [Fact]
        public void F1_DestroyingRenderTargetWithDepth_DisposesDepthTexture()
        {
            using var c = new ReviewComponents();
            var factory = SurfaceFactory(c);
            var collection = new GpuSurfaceCollection(Substitute.For<IFrameworkMessenger>());

            var surface = factory.CreateGpuSurface(false, 64, 64, PixelFormat.R8_G8_B8_A8_UNorm, true, SamplerType.Point, 1, false);
            var depth = surface.Framebuffer.DepthTarget.Value.Target;
            collection.Add(1UL, surface);

            c.Gd.WaitForIdle();
            collection.Remove(1UL);

            Assert.True(surface.Texture.IsDisposed, "colour texture disposed (control)");
            Assert.True(depth.IsDisposed, "depth texture should be disposed with its render target");
        }

        // R4-22: GpuSurfaceManager.ReInitialise -> Initalise (GpuSurfaceManager.cs:89-90) re-seeds the main
        // window auto-clear flags from the startup config, undoing SetMainWindowRenderTargetAutoClear* set at runtime.
        [Fact]
        public void T06_ReInitialise_KeepsMainWindowAutoClearFlagsSetAtRuntime()
        {
            var props = Substitute.For<IStartupPropertiesCache>();
            var userProps = Substitute.For<StartupConfig>();
            userProps.AutoClearMainWindowColourEachFrame = true;
            userProps.AutoClearMainWindowDepthEachFrame = true;
            props.User.Returns(userProps);

            var manager = new GpuSurfaceManager(Substitute.For<IApplicationAssembly>(), Substitute.For<IFontsAssembly>(),
                                                Substitute.For<ISurfaceAssembly>(), Substitute.For<IFrameworkMessenger>(),
                                                Substitute.For<IIdGenerator>(), props, Substitute.For<IGpuSurfaceCollection>(),
                                                Substitute.For<IImageLoader>(), Substitute.For<IGpuSurfaceFactory>(),
                                                Substitute.For<ISystemComponents>(), Substitute.For<IFileSystem>());

            manager.AutoClearMainWindowColour = false;
            manager.AutoClearMainWindowDepth = false;

            manager.ReInitialise();

            Assert.False(manager.AutoClearMainWindowColour);
            Assert.False(manager.AutoClearMainWindowDepth);
        }

        // R4-23: the colour texture takes the swapchain's sample count (GpuSurfaceFactory.cs:171) but the depth
        // texture is always Count1 (:175-178); a framebuffer can't mix them, and a multisampled texture can't be
        // bound as a sampled texture by the stages. Until MSAA is supported, both must be Count1.
        [Fact]
        public void T06_RenderTarget_ColourAndDepthUseTheSameSingleSampleCount()
        {
            var components = Substitute.For<ISystemComponents>();
            components.SwapChainFramebufferSampleCount.Returns(Yak2D.Internal.TextureSampleCount.X4);
            var descriptions = new List<TextureDescription>();
            components.Factory.CreateTexture(Arg.Do<TextureDescription>(d => descriptions.Add(d)));
            var factory = new GpuSurfaceFactory(Substitute.For<IFrameworkMessenger>(), components);

            Record.Exception(() => factory.CreateGpuSurface(false, 64, 64, PixelFormat.R8_G8_B8_A8_UNorm, true, SamplerType.Point, 1, false));

            Assert.Equal(2, descriptions.Count);
            Assert.All(descriptions, d => Assert.Equal(NeoVeldrid.TextureSampleCount.Count1, d.SampleCount));
        }

        // R4-25: HalveSize (ImageLoader.cs:130-160) maps each output pixel to a 2x2 block, so for an odd
        // dimension the last row/column of the source never reaches the next mip. A 3x1 strip (0,0,255) halves
        // to one pixel that should carry the 255 column (about 85), not 0.
        [Fact]
        public void T06_MipHalving_OddWidth_IncludesTheLastColumn()
        {
            var halve = typeof(ImageLoader).GetMethod("HalveSize", BindingFlags.NonPublic | BindingFlags.Static);
            var source = new[] { new RgbaByte(0, 0, 0, 255), new RgbaByte(0, 0, 0, 255), new RgbaByte(255, 255, 255, 255) };
            var args = new object[] { source, 3u, 1u, 0u, 0u };

            var result = (RgbaByte[])halve.Invoke(null, args);

            Assert.Equal(1u, (uint)args[3]); // mip size stays floor(w/2) as the graphics APIs require
            Assert.Single(result);
            Assert.InRange(result[0].R, (byte)80, (byte)90);
        }

        [Fact]
        public void T06_MipHalving_EvenSizes_AreUnchanged()
        {
            var halve = typeof(ImageLoader).GetMethod("HalveSize", BindingFlags.NonPublic | BindingFlags.Static);
            var source = new[] { new RgbaByte(0, 0, 0, 255), new RgbaByte(200, 200, 200, 255),
                                 new RgbaByte(100, 100, 100, 255), new RgbaByte(100, 100, 100, 255) };
            var args = new object[] { source, 2u, 2u, 0u, 0u };

            var result = (RgbaByte[])halve.Invoke(null, args);

            Assert.Single(result);
            Assert.Equal(100, result[0].R);
        }
    }
}
