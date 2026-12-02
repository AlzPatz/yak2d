using System;
using System.Collections.Generic;
using NeoVeldrid;
using NeoVeldrid.Sdl2;
using NSubstitute;
using Xunit;
using Yak2D.Core;
using Yak2D.Graphics;
using Yak2D.Internal;
using Yak2D.Surface;
using Yak2D.Tests.ManualFakes;

namespace Yak2D.Tests
{
    public class ReviewPass6FixesTests
    {
        private class FakeWindow : IWindow
        {
            public Sdl2Window RawWindow => null;
            public bool Exists => true;
            public bool Focused => true;
            public int X { get; set; }
            public int Y { get; set; }
            public uint Width { get; set; } = 640;
            public uint Height { get; set; } = 480;
            public float Opacity { get; set; }
            public bool Resizable { get; set; }
            public bool BorderVisible { get; set; }
            public Action Closed { get; set; }
            public Action Resized { get; set; }
            public Action FocusLost { get; set; }
            public Action FocusGained { get; set; }
            public Action Closing { get; set; }
            public WindowState WindowState { get; set; }
            public string Title { get; set; }
            public bool CursorVisible { get; set; }
            public InputSnapshot PumpEvents() => null;
            public void Close() { }
        }

        // P6-01: Display's handlers must follow the window across a device re-create
        [Fact]
        public void Display_StillHandlesWindowResize_AfterHandlersMoveToTheReplacementWindow()
        {
            var window1 = new FakeWindow();
            var window2 = new FakeWindow { Width = 800, Height = 600 };
            var device = Substitute.For<IDevice>();
            var components = Substitute.For<ISystemComponents>();
            components.Device.Returns(device);
            components.Window.Returns(window1);
            var appMessenger = Substitute.For<IApplicationMessenger>();

            var display = new Display(Substitute.For<IFrameworkMessenger>(), appMessenger, components, Substitute.For<IGpuSurfaceManager>());

            window1.Resized?.Invoke();
            device.Received(1).ResizeMainWindow(640, 480);

            // What CreateGraphicsDevice now does when it replaces the window
            SystemComponents.MoveWindowHandlers(window1, window2);
            components.Window.Returns(window2);
            device.ClearReceivedCalls();
            appMessenger.ClearReceivedCalls();

            window2.Resized?.Invoke();

            device.Received(1).ResizeMainWindow(800, 600);
            appMessenger.Received().QueueMessage(FrameworkMessage.WindowWasResized);
        }

        // P6-01 / R4-14: closing the old window must raise nothing (Core's Closed handler stops the loop)
        [Fact]
        public void MoveWindowHandlers_ClearsTheOldWindowAndMovesAllFive()
        {
            var from = new FakeWindow();
            var to = new FakeWindow();
            var hits = 0;
            from.Closed = () => hits++;
            from.Resized = () => hits++;
            from.FocusLost = () => hits++;
            from.FocusGained = () => hits++;
            from.Closing = () => hits++;

            SystemComponents.MoveWindowHandlers(from, to);

            Assert.Null(from.Closed);
            Assert.Null(from.Resized);
            Assert.Null(from.FocusLost);
            Assert.Null(from.FocusGained);
            Assert.Null(from.Closing);
            to.Closed(); to.Resized(); to.FocusLost(); to.FocusGained(); to.Closing();
            Assert.Equal(5, hits);
        }

        // R4-14 (17b): release closes the old window, so the handlers must be off it before release and on the new window after create
        [Fact]
        public void RecreateWithWindowHandlersMoved_OldWindowHasNoHandlersWhenReleasedAndNewWindowGetsAllFive()
        {
            var window1 = new FakeWindow();
            var window2 = new FakeWindow();
            IWindow current = window1;
            var hits = 0;
            var steps = new List<string>();
            window1.Closed = () => hits++;
            window1.Resized = () => hits++;
            window1.FocusLost = () => hits++;
            window1.FocusGained = () => hits++;
            window1.Closing = () => hits++;
            var hitsAfterRelease = -1;

            SystemComponents.RecreateWithWindowHandlersMoved(() => current,
                () =>
                {
                    steps.Add("release");
                    Assert.Null(window1.Closed);
                    Assert.Null(window1.Resized);
                    Assert.Null(window1.FocusLost);
                    Assert.Null(window1.FocusGained);
                    Assert.Null(window1.Closing);
                    // What ReleaseResources' Window.Close() raises
                    current.Closed?.Invoke();
                    hitsAfterRelease = hits;
                },
                () =>
                {
                    steps.Add("create");
                    current = window2;
                });

            Assert.Equal(new[] { "release", "create" }, steps);
            Assert.Equal(0, hitsAfterRelease);
            Assert.Null(window1.Closed);
            Assert.Null(window1.Resized);
            Assert.Null(window1.FocusLost);
            Assert.Null(window1.FocusGained);
            Assert.Null(window1.Closing);
            window2.Closed(); window2.Resized(); window2.FocusLost(); window2.FocusGained(); window2.Closing();
            Assert.Equal(5, hits);
        }

        // P6-02
        [Fact]
        public void SurfaceCopyStageRenderer_CopiesAMipMappedSourceTexture()
        {
            using var components = new DistortionFixesTests.ReviewComponents();
            var messenger = Substitute.For<IFrameworkMessenger>();
            var surfaceFactory = new GpuSurfaceFactory(messenger, components);

            var sourceTexture = components.Factory.CreateTexture(TextureDescription.Texture2D(4, 4, 3, 1, PixelFormat.R8_G8_B8_A8_UNorm, TextureUsage.Sampled));
            var source = surfaceFactory.CreateGpuSurfaceFromTexture(sourceTexture, false, false, SamplerType.Point);
            var staging = surfaceFactory.CreateGpuSurface(true, 4, 4, PixelFormat.R8_G8_B8_A8_UNorm, false, SamplerType.Point, 1, true);

            var surfaceManager = Substitute.For<IGpuSurfaceManager>();
            surfaceManager.RetrieveSurface(7UL, Arg.Any<GpuSurfaceType[]>()).Returns(staging);
            surfaceManager.RetrieveSurface(7UL).Returns(staging);
            var stage = Substitute.For<ISurfaceCopyStageModel>();
            stage.StagingTextureId.Returns(7UL);

            var renderer = new SurfaceCopyStageRenderer(messenger, components, surfaceManager);
            var cl = components.Gd.ResourceFactory.CreateCommandList();
            cl.Begin();
            var ex = Record.Exception(() => renderer.Render(cl, stage, source));
            cl.End();
            cl.Dispose();

            Assert.Null(ex);
            stage.DidNotReceive().SetPixelFormatAndCreateStagingTextureAndDataArray(Arg.Any<uint>(), Arg.Any<uint>(), Arg.Any<TexturePixelFormat>());
        }

        private sealed class RealComponents : ISystemComponents, IDisposable
        {
            public GraphicsDevice Gd { get; }
            public IDevice Device { get; }
            public IFactory Factory { get; }
            public RealComponents()
            {
                Gd = new FakeGraphicsDevice().Device;
                Device = new VeldridDevice(Gd);
                Factory = new VeldridFactory(new NeoVeldrid.Utilities.DisposeCollectorResourceFactory(Gd.ResourceFactory));
            }
            public IWindow Window => throw new NotImplementedException();
            public bool CurrentlyReinitialisingDevices => false;
            public GraphicsApi GraphicsApi => GraphicsApi.Vulkan;
            public TexturePixelFormat SwapChainFramebufferPixelFormat => TexturePixelFormat.B8_G8_R8_A8_UNorm;
            public Yak2D.Internal.TextureSampleCount SwapChainFramebufferSampleCount => Yak2D.Internal.TextureSampleCount.X1;
            public bool IsGraphicsApiSupported(GraphicsApi api) => true;
            public void RecreateDeviceAndReinitialiseAllResources(Action a) { }
            public void SetGraphicsApi(GraphicsApi api, Action a) { }
            public void ReleaseResources() => Dispose();
            public void Dispose() { Gd.WaitForIdle(); Factory.DisposeAll(); Gd.Dispose(); }
        }

        private static T[] ReadBack<T>(GraphicsDevice gd, DeviceBuffer source, int count) where T : unmanaged
        {
            var size = (uint)(count * System.Runtime.InteropServices.Marshal.SizeOf<T>());
            var staging = gd.ResourceFactory.CreateBuffer(new BufferDescription(size, BufferUsage.Staging));
            var cl = gd.ResourceFactory.CreateCommandList();
            cl.Begin();
            cl.CopyBuffer(source, 0, staging, 0, size);
            cl.End();
            gd.SubmitCommands(cl);
            gd.WaitForIdle();
            var view = gd.Map<T>(staging, MapMode.Read);
            var result = new T[count];
            for (var i = 0; i < count; i++) result[i] = view[i];
            gd.Unmap(staging);
            cl.Dispose();
            staging.Dispose();
            return result;
        }

        // P6-03: what the shader loop accumulates must be the whole normalised kernel
        [Theory]
        [InlineData(1)]
        [InlineData(2)]
        [InlineData(4)]
        public void GaussianBlurRenderer_UniformsCoverTheWholeNormalisedKernel(int samplesPerSide)
        {
            using var components = new RealComponents();
            var messenger = Substitute.For<IFrameworkMessenger>();
            var fileSystem = Substitute.For<IFileSystem>();
            var appAssembly = Substitute.For<IApplicationAssembly>();
            appAssembly.Name.Returns("App");
            appAssembly.GetManifestResourceNames().Returns(new List<string>());
            var shaderLoader = new ShaderLoader(new ShaderLoaderFunctions(messenger, components, appAssembly, new GraphicsAssembly(), fileSystem));
            var pipelineFactory = new PipelineFactory(components, new BlendStateConverter());
            var quad = new FullNdcSpaceQuadVertices(components);
            var cache = new GaussianBlurWeightsAndOffsetsCache();
            var renderer = new SinglePassGaussianBlurRenderer(components, shaderLoader, pipelineFactory, quad, cache);

            var surfaceFactory = new GpuSurfaceFactory(messenger, components);
            var source = surfaceFactory.CreateGpuSurface(false, 8, 8, PixelFormat.B8_G8_R8_A8_UNorm, false, SamplerType.Linear, 1, false);
            var target = surfaceFactory.CreateGpuSurface(false, 8, 8, PixelFormat.B8_G8_R8_A8_UNorm, false, SamplerType.Linear, 1, false);

            var cl = components.Gd.ResourceFactory.CreateCommandList();
            cl.Begin();
            renderer.Render(cl, new System.Numerics.Vector2(1.0f / 8.0f, 0.0f), samplesPerSide, source, target);
            cl.End();
            components.Gd.SubmitCommands(cl);
            components.Gd.WaitForIdle();
            cl.Dispose();

            var flags = System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance;
            var factorsBuffer = (DeviceBuffer)typeof(SinglePassGaussianBlurRenderer).GetField("_gaussianFactorsUniformBlockBuffer", flags).GetValue(renderer);
            var weightsBuffer = (DeviceBuffer)typeof(SinglePassGaussianBlurRenderer).GetField("_weightsAndOffsetsDeviceBuffer", flags).GetValue(renderer);
            var factors = ReadBack<GaussianBlurFactors>(components.Gd, factorsBuffer, 1)[0];
            var weights = ReadBack<GaussianBlurArrayComponent>(components.Gd, weightsBuffer, cache.WeightsAndOffsetsArraySize);

            var kernelSum = weights[0].Weight;
            for (var n = 1; n < factors.NumberOfSamples; n++) kernelSum += 2.0f * weights[n].Weight;
            var uploadedSum = weights[0].Weight;
            for (var n = 1; n <= samplesPerSide; n++) uploadedSum += 2.0f * weights[n].Weight;

            Assert.True(uploadedSum > 0.999f && uploadedSum < 1.001f, $"uploaded kernel sums to {uploadedSum}");
            Assert.True(kernelSum > 0.999f && kernelSum < 1.001f, $"shader reads a kernel summing to {kernelSum} (NumberOfSamples = {factors.NumberOfSamples})");
        }

        // P6-04
        [Fact]
        public void DrawStageBuffers_TopLayerAtFrontDepth_IsNotNegative()
        {
            var components = Substitute.For<ISystemComponents>();
            var properties = Substitute.For<IStartupPropertiesCache>();
            properties.Internal.Returns(new InternalStartUpProperties
            {
                DrawStageInitialSizeVertexBuffer = 12,
                DrawStageInitialSizeIndexBuffer = 36,
                DrawStageInitialMaxNumberOfLayersForDepthScaling = 10
            });
            var buffers = new DrawStageBuffers(components, properties);

            buffers.CopyAVertexToStagingArray(0, true, 0, System.Numerics.Vector2.Zero, 9, 0.0f, Colour.White, System.Numerics.Vector2.Zero, System.Numerics.Vector2.Zero, 0.0f);

            var z = buffers.ReturnStagedVertexDepth(0);
            Assert.True(z >= 0.0f, $"layer 9, depth 0 staged z = {z:R}");
        }

        // D-02
        [Fact]
        public void CreatePersistentDrawQueue_NullVertices_ThrowsYak2DException()
        {
            var drawing = new Drawing(Substitute.For<IFrameworkMessenger>(), Substitute.For<IRenderStageManager>(),
                                      new RenderStageVisitor(null, null, null, null, null, null, null, null, null, null, null, null, null, null),
                                      Substitute.For<IFontManager>(), Substitute.For<IGpuSurfaceManager>());
            var request = new DrawRequest { CoordinateSpace = CoordinateSpace.Screen, FillType = FillType.Coloured, Colour = Colour.White };

            Assert.Throws<Yak2DException>(() => drawing.CreatePersistentDrawQueue(1UL, new[] { request }));
        }

        [Fact]
        public void CreatePersistentDistortQueue_NullIndices_ThrowsYak2DException()
        {
            var drawing = new Drawing(Substitute.For<IFrameworkMessenger>(), Substitute.For<IRenderStageManager>(),
                                      new RenderStageVisitor(null, null, null, null, null, null, null, null, null, null, null, null, null, null),
                                      Substitute.For<IFontManager>(), Substitute.For<IGpuSurfaceManager>());
            var request = new DistortionDrawRequest { CoordinateSpace = CoordinateSpace.Screen, FillType = FillType.Coloured, Colour = Colour.White, Vertices = new Vertex2D[3] };

            Assert.Throws<Yak2DException>(() => drawing.CreatePersistentDistortQueue(1UL, new[] { request }));
        }
    }
}
