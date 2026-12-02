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
using Yak2D;

namespace Yak2D.Tests
{
    public class CameraFixesTests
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

        //F4: camera resource layouts are created per camera and never disposed
        [Fact]
        public void F4_DestroyedCameras_LeaveNoUndisposedResources()
        {
            using var c = new ReviewComponents();
            var before = c.Collected().Count;

            var cam2 = new CameraModel2D(c, 960, 540, 1.0f, Vector2.Zero);
            var cam3 = new CameraModel3D(c, new Vector3(0, 0, 5), Vector3.Zero, Vector3.UnitY, 60f, 16f / 9f, 0.1f, 100f);
            c.Gd.WaitForIdle();
            cam2.Destroy();
            cam3.Destroy();

            var leaked = c.Collected().Skip(before).Where(o => !ReviewComponents.IsDisposed(o)).Select(o => o.GetType().Name).ToList();
            Assert.True(leaked.Count == 0, "undisposed after Destroy: " + string.Join(", ", leaked));
        }

        // G8: CameraModel2D.SetZoom ignores zoom <= 0, and the constructor never set a default first, so a
        // camera created with zoom 0 (or negative) keeps _zoom = 0 and its world matrix divides by zero.
        [Fact]
        public void G8_Camera2D_CreatedWithZeroZoom_HasPositiveZoom()
        {
            var camera = new CameraModel2D(Substitute.For<ISystemComponents>(), 960, 540, 0.0f, Vector2.Zero);

            Assert.True(camera.GetWorldZoom() > 0.0f, string.Concat("zoom was ", camera.GetWorldZoom()));
        }

        private static int UpdateBufferCalls(IDevice device) =>
            device.ReceivedCalls().Count(c => c.GetMethodInfo().Name == nameof(IDevice.UpdateBuffer));

        // P2 F5: camera setters upload the Dynamic uniform buffer at once (CameraModel2D.cs:174, :193;
        // CameraModel3D.cs:118, :126) from user Update while the previous frame may still read it. Keep the
        // matrices on the CPU and upload when the resource set is next read (render recording, which runs after
        // the previous frame has completed).
        [Fact]
        public void T14_Camera2D_UploadsWhenTheResourceSetIsRead_NotInTheSetter()
        {
            var components = Substitute.For<ISystemComponents>();
            var camera = new CameraModel2D(components, 960, 540, 1.0f, Vector2.Zero);
            _ = camera.ResourceSet;
            components.Device.ClearReceivedCalls();

            camera.SetWorldFocus(new Vector2(10, 20));
            camera.SetWorldZoom(2.0f);
            camera.SetVirtualResolution(320, 180);
            Assert.Equal(0, UpdateBufferCalls(components.Device));
            Assert.Equal(2.0f, camera.GetWorldZoom()); // CPU-side state is still immediate

            _ = camera.ResourceSet;
            var afterFirstRead = UpdateBufferCalls(components.Device);
            Assert.InRange(afterFirstRead, 1, 2);

            _ = camera.ResourceSet;
            Assert.Equal(afterFirstRead, UpdateBufferCalls(components.Device));
        }

        [Fact]
        public void T14_Camera3D_UploadsWhenAResourceSetIsRead_NotInTheSetter()
        {
            var components = Substitute.For<ISystemComponents>();
            var camera = new CameraModel3D(components, new Vector3(0, 0, 5), Vector3.Zero, Vector3.UnitY, 60f, 16f / 9f, 0.1f, 100f);
            _ = camera.WvpResource;
            _ = camera.PositionResource;
            components.Device.ClearReceivedCalls();

            camera.SetCameraView(new Vector3(1, 2, 3), Vector3.Zero, Vector3.UnitY);
            camera.SetCameraProjection(45f, 1.0f, 0.1f, 50f);
            Assert.Equal(0, UpdateBufferCalls(components.Device));

            _ = camera.WvpResource;
            _ = camera.PositionResource;
            Assert.Equal(2, UpdateBufferCalls(components.Device));
        }

        // P3 F30: a zero virtual resolution is accepted (CameraModel2D.cs:160-164, CameraFactory.cs:15-30)
        // and gives an infinite orthographic matrix.
        [Fact]
        public void T14_Camera2D_ZeroVirtualResolution_Throws()
        {
            var components = Substitute.For<ISystemComponents>();
            Assert.Throws<Yak2DException>(() => new CameraModel2D(components, 0, 540, 1.0f, Vector2.Zero));

            var camera = new CameraModel2D(components, 960, 540, 1.0f, Vector2.Zero);
            Assert.Throws<Yak2DException>(() => camera.SetVirtualResolution(960, 0));
            Assert.Equal(new Point(960, 540), camera.GetVirtualResolution());
        }
    }
}
