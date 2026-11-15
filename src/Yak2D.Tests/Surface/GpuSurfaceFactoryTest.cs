using System;
using NSubstitute;
using Xunit;
using Yak2D.Internal;
using Yak2D.Surface;
using Yak2D.Tests.ManualFakes;

namespace Yak2D.Tests
{
    public class GpuSurfaceFactoryTest
    {
        [Fact]
        public void SurfaceFactory_CreateSurfaceFromTextureCatchesNullInput_ThrowsException()
        {
            var messenger = Substitute.For<IFrameworkMessenger>();

            var components = Substitute.For<ISystemComponents>();

            IGpuSurfaceFactory factory = new GpuSurfaceFactory(messenger, components);

            Assert.Throws<Yak2DException>(() => { factory.CreateGpuSurfaceFromTexture(null, false, false, SamplerType.Anisotropic); });

            components.ReleaseResources();
        }

        [Fact]
        public void SurfaceFactory_CreatesSurfaceFromTextureSucceeds_ComponentsAreNotNull()
        {
            var messenger = Substitute.For<IFrameworkMessenger>();

            var components = new FakeComponents();

            IGpuSurfaceFactory factory = new GpuSurfaceFactory(messenger, components);

            NeoVeldrid.Texture texture = components.Factory.CreateTexture(new NeoVeldrid.TextureDescription
            {
                Width = 64,
                Height = 64,
                ArrayLayers = 1,
                Depth = 1,
                Format = NeoVeldrid.PixelFormat.R32_G32_B32_A32_Float,
                MipLevels = 1,
                SampleCount = NeoVeldrid.TextureSampleCount.Count1,
                Type = NeoVeldrid.TextureType.Texture2D,
                Usage = NeoVeldrid.TextureUsage.Sampled
            });

            var surface = factory.CreateGpuSurfaceFromTexture(texture,
                                                              false,
                                                              false,
                                                              SamplerType.Anisotropic);

            Assert.Equal(texture, surface.Texture);
            Assert.NotNull(surface.TextureView);
            Assert.NotNull(surface.ResourceSet_TexMirror);
            Assert.NotNull(surface.ResourceSet_TexWrap);

            components.ReleaseResources();
        }

        [Fact]
        public void SurfaceFactory_CreatesSurfaceSucceeds_ComponentsAreNotNullAndTypeIsCorrect()
        {
            var messenger = Substitute.For<IFrameworkMessenger>();

            var components = new FakeComponents();

            IGpuSurfaceFactory factory = new GpuSurfaceFactory(messenger, components);

            var surface = factory.CreateGpuSurface(true,
                                                   100,
                                                   100,
                                                   NeoVeldrid.PixelFormat.R32_G32_B32_A32_Float,
                                                   false,
                                                   SamplerType.Anisotropic,
                                                   1,
                                                   false);

            Assert.Equal(GpuSurfaceType.RenderTarget | GpuSurfaceType.Internal, surface.Type);
            Assert.NotNull(surface.Texture);
            Assert.NotNull(surface.TextureView);
            Assert.NotNull(surface.ResourceSet_TexMirror);
            Assert.NotNull(surface.ResourceSet_TexWrap);

            components.ReleaseResources();
        }

        public static TheoryData<SamplerType> AllSamplerTypes()
        {
            var data = new TheoryData<SamplerType>();
            foreach (SamplerType samplerType in Enum.GetValues(typeof(SamplerType)))
            {
                data.Add(samplerType);
            }
            return data;
        }

        [Theory]
        [MemberData(nameof(AllSamplerTypes))]
        public void SurfaceFactory_SamplersFor_ReturnsNonNullWrapAndMirrorForEverySamplerType(SamplerType samplerType)
        {
            var messenger = Substitute.For<IFrameworkMessenger>();

            var components = new FakeComponents();

            var factory = new GpuSurfaceFactory(messenger, components);

            var (wrap, mirror) = factory.SamplersFor(samplerType);

            Assert.NotNull(wrap);
            Assert.NotNull(mirror);

            components.ReleaseResources();
        }

        [Fact]
        public void SurfaceFactory_SamplersFor_ThrowsNamingValueForUnknownSamplerType()
        {
            var messenger = Substitute.For<IFrameworkMessenger>();

            var components = new FakeComponents();

            var factory = new GpuSurfaceFactory(messenger, components);

            var ex = Assert.Throws<Yak2DException>(() => { factory.SamplersFor((SamplerType)999); });
            Assert.Contains("999", ex.Message);

            components.ReleaseResources();
        }

        [Theory]
        [MemberData(nameof(AllSamplerTypes))]
        public void SurfaceFactory_CreatesSurfaceFromTextureForEverySamplerType_ResourceSetsAreNotNull(SamplerType samplerType)
        {
            var messenger = Substitute.For<IFrameworkMessenger>();

            var components = new FakeComponents();

            IGpuSurfaceFactory factory = new GpuSurfaceFactory(messenger, components);

            NeoVeldrid.Texture texture = components.Factory.CreateTexture(new NeoVeldrid.TextureDescription
            {
                Width = 64,
                Height = 64,
                ArrayLayers = 1,
                Depth = 1,
                Format = NeoVeldrid.PixelFormat.R32_G32_B32_A32_Float,
                MipLevels = 1,
                SampleCount = NeoVeldrid.TextureSampleCount.Count1,
                Type = NeoVeldrid.TextureType.Texture2D,
                Usage = NeoVeldrid.TextureUsage.Sampled
            });

            var surface = factory.CreateGpuSurfaceFromTexture(texture, false, false, samplerType);

            Assert.NotNull(surface.ResourceSet_TexWrap);
            Assert.NotNull(surface.ResourceSet_TexMirror);

            components.ReleaseResources();
        }

        [Theory]
        [MemberData(nameof(AllSamplerTypes))]
        public void SurfaceFactory_CreatesSurfaceForEverySamplerType_ResourceSetsAreNotNull(SamplerType samplerType)
        {
            var messenger = Substitute.For<IFrameworkMessenger>();

            var components = new FakeComponents();

            IGpuSurfaceFactory factory = new GpuSurfaceFactory(messenger, components);

            var surface = factory.CreateGpuSurface(false,
                                                   64,
                                                   64,
                                                   NeoVeldrid.PixelFormat.R32_G32_B32_A32_Float,
                                                   false,
                                                   samplerType,
                                                   1,
                                                   false);

            Assert.NotNull(surface.ResourceSet_TexWrap);
            Assert.NotNull(surface.ResourceSet_TexMirror);

            components.ReleaseResources();
        }

        [Fact]
        public void SurfaceFactory_CreatesSurfaceCatchesInvalidInput_ThrowsExceptionWhenDimensionsAreZero()
        {
            var messenger = Substitute.For<IFrameworkMessenger>();

            var components = Substitute.For<ISystemComponents>();

            IGpuSurfaceFactory factory = new GpuSurfaceFactory(messenger, components);

            Assert.Throws<Yak2DException>(() => { factory.CreateGpuSurface(false, 0, 0, NeoVeldrid.PixelFormat.R32_G32_B32_A32_Float, false, SamplerType.Anisotropic, 1, false); });

            components.ReleaseResources();
        }

        [Fact]
        public void SurfaceFactory_CreatesSurfaceFromSwapChainOutputBufferCatchesNullInput_ThrowsException()
        {
            var messenger = Substitute.For<IFrameworkMessenger>();

            var components = Substitute.For<ISystemComponents>();

            IGpuSurfaceFactory factory = new GpuSurfaceFactory(messenger, components);

            Assert.Throws<Yak2DException>(() => { factory.CreateSurfaceFromSwapChainOutputBuffer(null); });

            components.ReleaseResources();
        }
    }
}