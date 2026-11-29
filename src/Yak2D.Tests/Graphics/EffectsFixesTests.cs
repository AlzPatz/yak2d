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
    public class EffectsFixesTests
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

        private static IShaderLoader LoaderReturningPackage()
        {
            var loader = Substitute.For<IShaderLoader>();
            loader.CreateShaderPackage(default, default, default, default, default, default, default, default)
                  .ReturnsForAnyArgs(_ => new ShaderPackage());
            return loader;
        }

        private static void AssertSampleTypeResetOnReinit(object renderer, Type type, Action reinit)
        {
            var field = type.GetField("_sampleType", BindingFlags.NonPublic | BindingFlags.Instance);
            //Simulate a frame having rendered (Render sets this after uploading the weights)
            field.SetValue(renderer, (ResizeSamplerType?)ResizeSamplerType.Average2x2);

            reinit();

            Assert.Null(field.GetValue(renderer));
        }

        // G6: DownSamplingRenderer and BloomSamplingRenderer cache the last ResizeSamplerType and only upload
        // the weights/offsets buffer when it changes. ReInitialiseGpuResources creates a NEW (empty) weights
        // buffer but does not reset the cache (SinglePassGaussianBlurRenderer.Initialise does reset its own),
        // so after a backend switch the new buffer is never filled while the sampler type stays the same.
        [Fact]
        public void G6_DownSamplingRenderer_ReInitialise_ForgetsUploadedSamplerType()
        {
            var renderer = new DownSamplingRenderer(Substitute.For<ISystemComponents>(), LoaderReturningPackage(),
                                                    Substitute.For<IPipelineFactory>(), Substitute.For<IFullNdcSpaceQuadVertexBuffer>(),
                                                    Substitute.For<IDownSamplerWeightsAndOffsets>());

            AssertSampleTypeResetOnReinit(renderer, typeof(DownSamplingRenderer), () => renderer.ReInitialiseGpuResources());
        }

        [Fact]
        public void G6b_BloomSamplingRenderer_ReInitialise_ForgetsUploadedSamplerType()
        {
            var renderer = new BloomSamplingRenderer(Substitute.For<ISystemComponents>(), LoaderReturningPackage(),
                                                     Substitute.For<IPipelineFactory>(), Substitute.For<IFullNdcSpaceQuadVertexBuffer>(),
                                                     Substitute.For<IDownSamplerWeightsAndOffsets>());

            AssertSampleTypeResetOnReinit(renderer, typeof(BloomSamplingRenderer), () => renderer.ReInitialiseGpuResources());
        }

        private static T Field<T>(object o, string name) =>
            (T)o.GetType().GetField(name, BindingFlags.NonPublic | BindingFlags.Instance).GetValue(o);

        private static object FieldObj(object o, string name) =>
            o.GetType().GetField(name, BindingFlags.NonPublic | BindingFlags.Instance).GetValue(o);

        private static OldMovieConfiguration RollingOldMovie() => new OldMovieConfiguration
        {
            Intensity = 1.0f,
            Scratch = 0.02f,
            Noise = 0.1f,
            RndShiftCutOff = 1.0f,
            RndShiftScalar = 0.3f,
            Dim = 0.3f,
            ProbabilityRollStarts = 1.0f,   // NextDouble() < 1 always: a roll starts on the first Update
            ProbabilityRollEnds = 0.0f,
            RollSpeedMin = 1.0f,
            RollSpeedMax = 2.0f,
            RollAccelerationMin = 10.0f,
            RollAccelerationMax = 20.0f,
            RollShakeFactor = 0.0f,
            RollOverallScale = 0.0f,
            OverExposureProbabilityStart = 0.0f,
            OverExposureFlickerTimeMin = 10.0f,
            OverExposureFlickerTimeMax = 20.0f,
            OverExposureIntensityMin = 1.0f,
            OverExposureIntensityMax = 2.0f,
            OverExposureOscillationsMin = 1,
            OverExposureOscillationsMax = 2
        };

        // P5-01: StyleEffectsStageModel.cs:354 reads
        //   RollAcceleration = _oldMovieCurrent.RollAccelerationMin = (rnd * (Max - Min));
        // '=' where '+' was meant: the roll acceleration is drawn from [0, Max-Min) instead of [Min, Max),
        // and the user's RollAccelerationMin is overwritten every time a roll starts.
        [Fact]
        public void P5_01_OldMovieRollStart_KeepsRollAccelerationMinAndPicksAccelerationInRange()
        {
            var model = new StyleEffectsStageModel(Substitute.For<IFrameworkMessenger>(), Substitute.For<ISystemComponents>());
            var config = RollingOldMovie();
            model.SetOldMovieTransition(ref config, 0.0f);

            model.Update(0.016f);

            var current = Field<OldMovieConfiguration>(model, "_oldMovieCurrent");
            var props = FieldObj(model, "_oldMovieProperties");
            var accel = (float)props.GetType().GetField("RollAcceleration").GetValue(props);
            var rolling = (bool)props.GetType().GetField("IsRolling").GetValue(props);

            Assert.True(rolling);
            Assert.Equal(10.0f, current.RollAccelerationMin);
            Assert.InRange(accel, 10.0f, 20.0f);
        }

        // P5-02: ProcessOldMovieTransition (StyleEffectsStageModel.cs:622-653) interpolates every
        // OldMovieConfiguration field except Dim, so a timed transition never changes Dim.
        [Fact]
        public void P5_02_OldMovieTimedTransition_ReachesTargetDim()
        {
            var model = new StyleEffectsStageModel(Substitute.For<IFrameworkMessenger>(), Substitute.For<ISystemComponents>());
            var start = OldMovieConfiguration.PreSet(0.0f); // Dim 0
            model.SetOldMovieTransition(ref start, 0.0f);
            var target = OldMovieConfiguration.PreSet(1.0f); // Dim 1
            model.SetOldMovieTransition(ref target, 1.0f);

            model.Update(0.5f);
            model.Update(0.6f); // transition complete

            var current = Field<OldMovieConfiguration>(model, "_oldMovieCurrent");
            Assert.Equal(target.Intensity, current.Intensity); // control: interpolated fields arrive
            Assert.Equal(target.Dim, current.Dim);
        }

        private static int UpdateBufferCalls(IDevice device) =>
            device.ReceivedCalls().Count(c => c.GetMethodInfo().Name == nameof(IDevice.UpdateBuffer));

        // P2 F5: SetEffectTransition(config, 0) writes the Dynamic uniform buffer at once
        // (ColourEffectsStageModel.cs:89 via :92-109), from user Update, while the previous frame can still be
        // reading it on the GPU. The write must wait for the model's Update, which Graphics.Render runs after
        // the previous frame has completed.
        [Fact]
        public void T04_ColourEffects_ZeroSecondTransition_UploadsOnUpdateNotInTheSetter()
        {
            var components = Substitute.For<ISystemComponents>();
            var model = new ColourEffectsStageModel(Substitute.For<IFrameworkMessenger>(), components);
            components.Device.ClearReceivedCalls();

            var config = new ColourEffectConfiguration { Opacity = 0.5f };
            var seconds = 0.0f;
            model.SetEffectTransition(ref config, ref seconds);
            Assert.Equal(0, UpdateBufferCalls(components.Device));

            model.Update(0.016f);
            Assert.Equal(1, UpdateBufferCalls(components.Device));

            model.Update(0.016f);
            Assert.Equal(1, UpdateBufferCalls(components.Device)); // nothing new to upload
        }

        [Fact]
        public void T04_StyleEffects_ZeroSecondTransitions_UploadOnUpdateNotInTheSetters()
        {
            var components = Substitute.For<ISystemComponents>();
            var model = new StyleEffectsStageModel(Substitute.For<IFrameworkMessenger>(), components);
            components.Device.ClearReceivedCalls();

            var pix = PixellateConfiguration.PreSet(0.5f);
            var edge = EdgeDetectionConfiguration.PreSet(0.5f);
            var crt = CrtEffectConfiguration.PreSet(0.5f, 1.0f);
            model.SetPixellateTransition(ref pix, 0.0f);
            model.SetEdgeDetectionTransition(ref edge, 0.0f);
            model.SetCrtEffectTransition(ref crt, 0.0f);
            Assert.Equal(0, UpdateBufferCalls(components.Device));

            model.Update(0.016f);
            Assert.Equal(3, UpdateBufferCalls(components.Device));
        }

        // P2 F4: the per-stage ResourceLayouts (ColourEffectsStageModel.cs:60, StyleEffectsStageModel.cs:292)
        // are not kept, so DestroyResources can't dispose them.
        [Fact]
        public void T04_ColourAndStyle_DestroyResources_LeaveNoUndisposedGpuObjects()
        {
            using var c = new ReviewComponents();
            var before = c.Collected().Count;

            var colour = new ColourEffectsStageModel(Substitute.For<IFrameworkMessenger>(), c);
            var style = new StyleEffectsStageModel(Substitute.For<IFrameworkMessenger>(), c);
            c.Gd.WaitForIdle();
            colour.DestroyResources();
            style.DestroyResources();

            var leaked = c.Collected().Skip(before).Where(o => !ReviewComponents.IsDisposed(o)).Select(o => o.GetType().Name).ToList();
            Assert.True(leaked.Count == 0, "undisposed after DestroyResources: " + string.Join(", ", leaked));
        }

        // P2 F6: StyleEffectsStageRenderer.Render (StyleEffectsStageRenderer.cs:137) writes the stage's
        // PixellateBuffer, which carries the target's TexelSize, with Device.UpdateBuffer while the frame's
        // command list is being recorded. Two renders of one stage into targets of different sizes in one
        // frame both see the last value. The write must be recorded on the command list (cl.UpdateBuffer).
        // This test only proves the device-level write is gone; the ordering itself needs a GPU readback.
        [Fact]
        public void T04_StyleRenderer_WritesTexelSizeThroughTheCommandList_NotTheDevice()
        {
            using var c = new ReviewComponents();
            var device = Substitute.For<IDevice>();
            var components = Substitute.For<ISystemComponents>();
            components.Device.Returns(device);
            components.Factory.Returns(c.Factory);

            var texture = c.Gd.ResourceFactory.CreateTexture(TextureDescription.Texture2D(64, 32, 1, 1, PixelFormat.B8_G8_R8_A8_UNorm, TextureUsage.RenderTarget | TextureUsage.Sampled));
            var framebuffer = c.Gd.ResourceFactory.CreateFramebuffer(new FramebufferDescription(null, texture));
            device.SwapchainFramebuffer.Returns(framebuffer);

            var renderer = new StyleEffectsStageRenderer(Substitute.For<IFrameworkMessenger>(), components, LoaderReturningPackage(),
                                                         Substitute.For<IPipelineFactory>(), Substitute.For<IFullNdcSpaceQuadVertexBuffer>(),
                                                         Substitute.For<IGpuSurfaceManager>(), Substitute.For<IViewportManager>());
            var target = new GpuSurface { Framebuffer = framebuffer };
            var source = new GpuSurface { Framebuffer = framebuffer };
            var buffer = c.Gd.ResourceFactory.CreateBuffer(new BufferDescription(32, BufferUsage.UniformBuffer | BufferUsage.Dynamic));
            var stage = Substitute.For<IStyleEffectsStageModel>();
            stage.PixellateBuffer.Returns(buffer);
            var cl = c.Gd.ResourceFactory.CreateCommandList();
            cl.Begin();

            Record.Exception(() => renderer.Render(cl, stage, source, target)); // later binds use substitutes and may throw

            Assert.Equal(0, UpdateBufferCalls(device));

            cl.Dispose();
            buffer.Dispose();
            framebuffer.Dispose();
            texture.Dispose();
        }
    }
}
