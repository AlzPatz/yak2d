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
    public class CustomShaderFixesTests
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

        private static (CustomShaderStageModel model, ISystemComponents components, IShaderLoader loader) Build(
            ShaderUniformDescription[] uniforms, ShaderPackage package = null, ISystemComponents components = null)
        {
            components ??= Substitute.For<ISystemComponents>();
            var device = Substitute.For<IDevice>();
            device.SwapchainFramebufferOutputDescription.Returns(new OutputDescription
            {
                ColorAttachments = new OutputAttachmentDescription[] { },
                DepthAttachment = new OutputAttachmentDescription(),
                SampleCount = NeoVeldrid.TextureSampleCount.Count1
            });
            components.Device.Returns(device);
            var loader = Substitute.For<IShaderLoader>();
            loader.CreateShaderPackage(default, default, default, default, default, default, default, default)
                  .ReturnsForAnyArgs(_ => package ?? new ShaderPackage
                  {
                      Description = new ShaderSetDescription(),
                      UniformResourceLayout = new ResourceLayout[] { }
                  });
            var model = new CustomShaderStageModel(Substitute.For<IFrameworkMessenger>(), components, loader,
                                                   Substitute.For<IPipelineFactory>(), new BlendStateConverter(),
                                                   "test", AssetSourceEnum.Embedded, uniforms, BlendState.Alpha, false);
            return (model, components, loader);
        }

        private static ShaderUniformDescription Texture(string name) =>
            new ShaderUniformDescription { Name = name, UniformType = ShaderUniformType.Texture };

        private static ShaderUniformDescription Data(string name) =>
            new ShaderUniformDescription { Name = name, UniformType = ShaderUniformType.Data, SizeInBytes = 16 };

        private static int UpdateBufferCalls(IDevice device) =>
            device.ReceivedCalls().Count(c => c.GetMethodInfo().Name == nameof(IDevice.UpdateBuffer));

        // P1 N4: a 5th texture uniform is skipped with `continue` (CustomShaderStageModel.cs:141-145), so the
        // pipeline has one resource set fewer than NumberUserUniforms and every later uniform binds to the
        // wrong slot. Reject the description instead.
        [Fact]
        public void T05_MoreThanFourTextureUniforms_Throws()
        {
            var uniforms = new[] { Texture("t0"), Texture("t1"), Texture("t2"), Texture("t3"), Texture("t4"), Data("d") };

            Assert.Throws<Yak2DException>(() => Build(uniforms));
        }

        [Fact]
        public void T05_FourTextureUniforms_AreAccepted()
        {
            var uniforms = new[] { Texture("t0"), Texture("t1"), Texture("t2"), Texture("t3"), Data("d") };

            var (model, _, _) = Build(uniforms);

            Assert.Equal(5, model.NumberUserUniforms);
        }

        //The framework's precompiled shader for the device's backend, picked as ShaderLoaderFunctions.GetShaderFileInfo
        //does (Shaders/<Api>/<name>.<ext>), so a D3D11 device never gets SPIR-V. NeoVeldrid's GraphicsBackend has
        //no Metal member (FakeGraphicsDevice and GraphicsApiConverter comment Metal out too), so there is no Metal case
        private static ShaderDescription EmbeddedShader(GraphicsBackend backend, ShaderStages stage, string name)
        {
            string suffix;
            const string entryPoint = "main";
            switch (backend)
            {
                case GraphicsBackend.Vulkan: suffix = ".Vulkan." + name + ".spv"; break;
                case GraphicsBackend.OpenGL: suffix = ".OpenGL." + name + ".glsl"; break;
                case GraphicsBackend.Direct3D11: suffix = ".Direct3D." + name + ".hlsl.bytes"; break;
                default: throw new NotSupportedException("No embedded shader for backend " + backend);
            }
            var assembly = typeof(CustomShaderStageModel).Assembly;
            var resource = assembly.GetManifestResourceNames().Single(n => n.EndsWith(suffix));
            using var stream = assembly.GetManifestResourceStream(resource);
            using var ms = new System.IO.MemoryStream();
            stream.CopyTo(ms);
            return new ShaderDescription(stage, ms.ToArray(), entryPoint);
        }

        // P2 F10 / P1 N9 / P2 F4: DestroyResources (CustomShaderStageModel.cs:266-274) disposes the uniform
        // buffers, sets and pipeline, but not the shader package's two shaders and layouts, nor the layout made
        // per data uniform (:213). Real device; shaders from the framework's embedded shaders for its backend.
        [Fact]
        public void T05_DestroyResources_DisposesShadersAndLayouts()
        {
            using var c = new ReviewComponents();
            var before = c.Collected().Count;
            var vs = c.Factory.CreateShader(EmbeddedShader(c.Gd.BackendType, ShaderStages.Vertex, "Vertex2D"));
            var fs = c.Factory.CreateShader(EmbeddedShader(c.Gd.BackendType, ShaderStages.Fragment, "ColourFragment"));
            var packageLayout = c.Factory.CreateResourceLayout(new ResourceLayoutDescription(
                new ResourceLayoutElementDescription("d", ResourceKind.UniformBuffer, ShaderStages.Fragment)));
            var package = new ShaderPackage
            {
                Description = new ShaderSetDescription(new VertexLayoutDescription[] { }, new[] { vs, fs }),
                UniformResourceLayout = new[] { packageLayout }
            };
            var components = Substitute.For<ISystemComponents>();
            components.Factory.Returns(c.Factory);
            var (model, _, _) = Build(new[] { Data("d") }, package, components);
            c.Gd.WaitForIdle();

            model.DestroyResources();

            var leaked = c.Collected().Skip(before).Where(o => !ReviewComponents.IsDisposed(o)).Select(o => o.GetType().Name).ToList();
            Assert.True(leaked.Count == 0, "undisposed after DestroyResources: " + string.Join(", ", leaked));
        }

        // P2 F5: SetUniformValue writes the Dynamic uniform buffer at once (CustomShaderStageModel.cs:245, :258)
        // from user Update, while the previous frame may still read it. Keep the bytes and upload in Update,
        // which Graphics.Render runs after the previous frame completed. The last value set wins.
        [Fact]
        public void T05_SetUniformValue_UploadsOnUpdateNotInTheSetter()
        {
            var (model, components, _) = Build(new[] { Data("d"), Data("e") });
            components.Device.ClearReceivedCalls();

            model.SetUniformValue("d", new Vector4(1, 2, 3, 4));
            model.SetUniformValue("d", new Vector4(5, 6, 7, 8));
            model.SetUniformValue("e", new[] { 1.0f, 2.0f, 3.0f, 4.0f });
            Assert.Equal(0, UpdateBufferCalls(components.Device));

            model.Update(0.016f);
            Assert.Equal(2, UpdateBufferCalls(components.Device)); // one per dirty uniform, latest value

            model.Update(0.016f);
            Assert.Equal(2, UpdateBufferCalls(components.Device)); // nothing new
        }
    }
}
