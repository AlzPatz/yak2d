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
    public class DrawStageBuffersFixesTests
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

        //F2: growing a draw stage's vertex/index buffers replaces the DeviceBuffer without disposing the old one
        [Fact]
        public void F2_GrowingDrawStageBuffers_DisposesOldBuffers()
        {
            using var c = new ReviewComponents();
            var props = Substitute.For<IStartupPropertiesCache>();
            props.Internal.Returns(new InternalStartUpProperties
            {
                DrawStageInitialSizeVertexBuffer = 12,
                DrawStageInitialSizeIndexBuffer = 36,
                DrawStageInitialMaxNumberOfLayersForDepthScaling = 12
            });
            var buffers = new DrawStageBuffers(c, props);

            var oldVb = buffers.VertexBuffer;
            var oldIb = buffers.IndexBuffer;

            buffers.EnsureVertexBufferIsLargeEnough(1000, true);
            buffers.EnsureIndexBufferIsLargeEnough(1000, true);

            Assert.NotSame(oldVb, buffers.VertexBuffer);
            Assert.True(oldVb.IsDisposed, "old vertex buffer should be disposed when the buffer grows");
            Assert.True(oldIb.IsDisposed, "old index buffer should be disposed when the buffer grows");
        }

        // G9 (latent): the boundsCheck path of CopyAnIndexToStagingArray / CopyAVertexToStagingArray passes
        // the index as the required size, so index == Length is not grown and the write is out of range.
        [Fact]
        public void G9_DrawStageBuffers_BoundsCheckedIndexWriteAtLength_Grows()
        {
            var properties = Substitute.For<IStartupPropertiesCache>();
            properties.Internal.Returns(new InternalStartUpProperties
            {
                DrawStageInitialSizeVertexBuffer = 12,
                DrawStageInitialSizeIndexBuffer = 36,
                DrawStageInitialMaxNumberOfLayersForDepthScaling = 12
            });

            var buffers = new DrawStageBuffers(Substitute.For<ISystemComponents>(), properties);

            var ex = Record.Exception(() => buffers.CopyAnIndexToStagingArray(36u, 7u, true));

            Assert.Null(ex);
        }

        // P1 N10: the initial index buffer size is rounded with the VERTEX size's remainder
        // (DrawStageBuffers.cs:30-33), so a non-multiple-of-3 index size is kept as is, and 0 is allowed.
        [Theory]
        [InlineData(12, 10, 12u)]
        [InlineData(10, 12, 12u)]
        [InlineData(12, 0, 3u)]
        public void T08_InitialIndexBufferSize_IsAPositiveMultipleOfThree(int vertexSize, int indexSize, uint expected)
        {
            var properties = Substitute.For<IStartupPropertiesCache>();
            properties.Internal.Returns(new InternalStartUpProperties
            {
                DrawStageInitialSizeVertexBuffer = vertexSize,
                DrawStageInitialSizeIndexBuffer = indexSize,
                DrawStageInitialMaxNumberOfLayersForDepthScaling = 12
            });

            var buffers = new DrawStageBuffers(Substitute.For<ISystemComponents>(), properties);

            Assert.Equal(expected, buffers.IndexBufferSize);
        }

        // G9 also covers the vertex path (DrawStageBuffers.cs CopyAVertexToStagingArray with boundsCheck).
        [Fact]
        public void T08_BoundsCheckedVertexWriteAtLength_Grows()
        {
            var properties = Substitute.For<IStartupPropertiesCache>();
            properties.Internal.Returns(new InternalStartUpProperties
            {
                DrawStageInitialSizeVertexBuffer = 12,
                DrawStageInitialSizeIndexBuffer = 36,
                DrawStageInitialMaxNumberOfLayersForDepthScaling = 12
            });
            var buffers = new DrawStageBuffers(Substitute.For<ISystemComponents>(), properties);
            var v = new Vertex2D();

            var ex = Record.Exception(() => buffers.CopyAVertexToStagingArray(12, false, 0, 0, 0.5f, ref v, true));
            Assert.Null(ex);
        }
    }
}
