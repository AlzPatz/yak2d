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
    public class MeshFixesTests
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

        // G5: MeshRenderStageModel.SetLights with transitionSeconds == 0 applies the lights but has no
        // 'return' (SetLightingProperties does), so it falls through and starts a 0-second transition.
        // The next Update divides by zero: Update(0) gives fraction NaN and every light becomes NaN.
        [Fact]
        public void G5_MeshSetLights_ZeroSeconds_DoesNotStartTransition()
        {
            var components = Substitute.For<ISystemComponents>();
            var meshBuilder = Substitute.For<IQuadMeshBuilder>();
            meshBuilder.Build(Arg.Any<float>(), Arg.Any<float>()).Returns(new Vertex3D[3]);

            var model = new MeshRenderStageModel(Substitute.For<IFrameworkMessenger>(), components, meshBuilder);

            var light = new MeshRenderLightConfiguration
            {
                LightType = LightType.Directional,
                Position = new Vector3(1.0f, 2.0f, 3.0f),
                Colour = Vector3.One,
                AmbientCoefficient = 0.2f
            };

            model.SetLights(new[] { light }, 0.0f);
            model.Update(0.0f);

            var transitioning = (bool)typeof(MeshRenderStageModel)
                .GetField("_isTransitioningLights", BindingFlags.NonPublic | BindingFlags.Instance).GetValue(model);
            var lights = (MeshRenderLightConfiguration[])typeof(MeshRenderStageModel)
                .GetField("_currentLights", BindingFlags.NonPublic | BindingFlags.Instance).GetValue(model);

            Assert.False(float.IsNaN(lights[0].Position.X), "light 0 position became NaN after Update(0)");
            Assert.Equal(new Vector3(1.0f, 2.0f, 3.0f), lights[0].Position);
            Assert.False(transitioning);
        }

        // G5b: SetLights with fewer than 8 configs only fills _previousLights/_targetLights for the lights
        // supplied, but the transition interpolates all 8. Lights not supplied are driven towards whatever
        // is left in _targetLights (default(struct) at first: black, zero ambient). With a 0-second set the
        // fall-through from G5 triggers this on the next ordinary frame.
        [Fact]
        public void G5b_MeshSetLights_OneLight_LeavesOtherLightsUnchanged()
        {
            var meshBuilder = Substitute.For<IQuadMeshBuilder>();
            meshBuilder.Build(Arg.Any<float>(), Arg.Any<float>()).Returns(new Vertex3D[3]);
            var model = new MeshRenderStageModel(Substitute.For<IFrameworkMessenger>(), Substitute.For<ISystemComponents>(), meshBuilder);

            var lightsField = typeof(MeshRenderStageModel).GetField("_currentLights", BindingFlags.NonPublic | BindingFlags.Instance);
            var before = ((MeshRenderLightConfiguration[])lightsField.GetValue(model))[1];

            model.SetLights(new[] { new MeshRenderLightConfiguration { Colour = Vector3.One, AmbientCoefficient = 0.5f } }, 0.0f);
            model.Update(0.016f);

            var after = ((MeshRenderLightConfiguration[])lightsField.GetValue(model))[1];

            Assert.Equal(before.Colour, after.Colour);
            Assert.Equal(before.AmbientCoefficient, after.AmbientCoefficient);
        }

        // P5-06c: CrtMeshBuilderFunctions.AdjustFracXForCornerRoundingIfRequired (CrtMeshBuilderFunctions.cs:155-168).
        // On the last row fracY = (n-1) * (1/(n-1)) lands a hair below 1, so fractionThroughCorner is a tiny negative,
        // adjacent a hair above 1, and Math.Sqrt(1 - adjacent^2) is NaN: with any cornerRoundingFraction > 0 the whole
        // bottom row of vertices is NaN (16 of 256 here; the samples' CreateCrtMesh(320,180,128,0.1f,0.5f) loses 128).
        [Fact]
        public void P5_06c_CrtMesh_WithCornerRounding_AllPositionsFinite()
        {
            var builder = new CrtMeshBuilder(new CrtMeshBuilderFunctions(), new VertexLinearGridToTriangleListTool());
            var mesh = builder.Build(4, 3, 16, 0.2f, 0.1f);
            Assert.True(mesh.Length > 0 && mesh.Length % 3 == 0);
            var bad = mesh.Count(v => !float.IsFinite(v.Position.X) || !float.IsFinite(v.Position.Y) || !float.IsFinite(v.Position.Z)
                                   || !float.IsFinite(v.Normal.X));
            Assert.Equal(0, bad);
        }

        // P5-06d: horizontalAngularCurvatureFraction 0 (allowed by the clamp and the doc's "0.0 to 1.0") makes
        // CalculateRadiusOfVirtualSphereFromPatchFeatures return float.MaxValue and every patch x equal, so
        // DeformSurfacePatchToFitRequiredDimensions scales by width/0: every position is infinite.
        [Fact]
        public void P5_06d_CrtMesh_ZeroCurvature_IsAFlatFiniteMeshOfTheRequestedSize()
        {
            var builder = new CrtMeshBuilder(new CrtMeshBuilderFunctions(), new VertexLinearGridToTriangleListTool());
            var mesh = builder.Build(4, 3, 16, 0.0f, 0.0f);
            Assert.All(mesh, v => Assert.True(float.IsFinite(v.Position.X) && float.IsFinite(v.Position.Y) && float.IsFinite(v.Position.Z), $"pos {v.Position}"));
            Assert.Equal(4.0f, mesh.Max(v => v.Position.X) - mesh.Min(v => v.Position.X), 3);
            Assert.Equal(3.0f, mesh.Max(v => v.Position.Y) - mesh.Min(v => v.Position.Y), 3);
        }

        private static MeshRenderStageModel Mesh(ISystemComponents components)
        {
            var meshBuilder = Substitute.For<IQuadMeshBuilder>();
            meshBuilder.Build(Arg.Any<float>(), Arg.Any<float>()).Returns(new Vertex3D[3]);
            return new MeshRenderStageModel(Substitute.For<IFrameworkMessenger>(), components, meshBuilder);
        }

        private static int UniformUploads(IDevice device) =>
            device.ReceivedCalls().Count(c => c.GetMethodInfo().Name == nameof(IDevice.UpdateBuffer)
                                              && c.GetMethodInfo().IsGenericMethod
                                              && (c.GetMethodInfo().GetGenericArguments()[0] == typeof(LightProperties)
                                                  || c.GetMethodInfo().GetGenericArguments()[0] == typeof(Light)));

        // P1 N1 / P3 F17: NumberOfActiveLights is never clamped (MeshRenderStageModel.cs:152); the shader loops
        // i < NumLights over Lights[MAX_LIGHTS = 8], so 12 reads past the array and -3 is passed as is.
        [Theory]
        [InlineData(12, 8)]
        [InlineData(-3, 0)]
        [InlineData(5, 5)]
        public void T13_NumberOfActiveLights_IsClampedToTheShaderArray(int requested, int expected)
        {
            var components = Substitute.For<ISystemComponents>();
            var uploaded = int.MinValue;
            components.Device.When(d => d.UpdateBuffer(Arg.Any<DeviceBuffer>(), Arg.Any<uint>(), ref Arg.Any<LightProperties>()))
                             .Do(c => uploaded = ((LightProperties)c.Args()[2]).NumLights);
            var model = Mesh(components);

            var config = new MeshRenderLightingPropertiesConfiguration { NumberOfActiveLights = requested, Shininess = 8.0f };
            model.SetLightingProperties(ref config, 0.0f);
            model.Update(0.016f);

            Assert.Equal(expected, uploaded);
        }

        // P3 F33: a null lights array throws NullReferenceException at MeshRenderStageModel.cs:170.
        [Fact]
        public void T13_SetLights_Null_ThrowsYak2DException()
        {
            var model = Mesh(Substitute.For<ISystemComponents>());

            Assert.Throws<Yak2DException>(() => model.SetLights(null, 0.0f));
        }

        // P2 F5: zero-second SetLightingProperties / SetLights write Dynamic uniform buffers at once
        // (MeshRenderStageModel.cs:155, :215) while the previous frame may still read them. Upload in Update.
        [Fact]
        public void T13_ZeroSecondSetters_UploadOnUpdateNotInTheSetter()
        {
            var components = Substitute.For<ISystemComponents>();
            var model = Mesh(components);
            components.Device.ClearReceivedCalls();

            var config = new MeshRenderLightingPropertiesConfiguration { NumberOfActiveLights = 1, Shininess = 8.0f };
            model.SetLightingProperties(ref config, 0.0f);
            model.SetLights(new[] { new MeshRenderLightConfiguration { LightType = LightType.Directional, Colour = Vector3.One } }, 0.0f);
            Assert.Equal(0, UniformUploads(components.Device));

            model.Update(0.016f);
            Assert.Equal(2, UniformUploads(components.Device));

            model.Update(0.016f);
            Assert.Equal(2, UniformUploads(components.Device));
        }

        // P2 F4: the two per-stage ResourceLayouts (MeshRenderStageModel.cs:66, :78) are not kept, so
        // DestroyResources leaks them.
        [Fact]
        public void T13_DestroyResources_LeavesNoUndisposedGpuObjects()
        {
            using var c = new ReviewComponents();
            var before = c.Collected().Count;
            var model = Mesh(c);
            c.Gd.WaitForIdle();

            model.DestroyResources();

            var leaked = c.Collected().Skip(before).Where(o => !ReviewComponents.IsDisposed(o)).Select(o => o.GetType().Name).ToList();
            Assert.True(leaked.Count == 0, "undisposed after DestroyResources: " + string.Join(", ", leaked));
        }
    }
}
