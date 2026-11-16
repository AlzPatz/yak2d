using NSubstitute;
using Xunit;
using Xunit.Sdk;
using Yak2D.Internal;
using Yak2D.Surface;

namespace Yak2D.Tests
{
    public class GpuSurfaceManagerTest
    {
        private IGpuSurfaceManager SetUpManagerWithFakes()
        {
            return SetUpManagerWithFakes(out _, out _);
        }

        private IGpuSurfaceManager SetUpManagerWithFakes(out IGpuSurfaceCollection surfaceCollection, out IIdGenerator id)
        {
            var components = Substitute.For<ISystemComponents>();
            var appassembly = Substitute.For<IApplicationAssembly>();
            var fonts = Substitute.For<IFontsAssembly>();
            var surface = Substitute.For<ISurfaceAssembly>();
            var messenger = Substitute.For<IFrameworkMessenger>();
            id = Substitute.For<IIdGenerator>();
            var props = Substitute.For<IStartupPropertiesCache>();
            surfaceCollection = Substitute.For<IGpuSurfaceCollection>();
            var imagesharp = Substitute.For<IImageLoader>();
            var surfacefactory = Substitute.For<IGpuSurfaceFactory>();
            var filesystem = Substitute.For<IFileSystem>();

            var userProps = Substitute.For<StartupConfig>();
            userProps.AutoClearMainWindowColourEachFrame = true;
            userProps.AutoClearMainWindowDepthEachFrame = true;
            props.User.Returns(userProps);

            IGpuSurfaceManager manager = new GpuSurfaceManager(appassembly,
                                                               fonts,
                                                               surface,
                                                               messenger,
                                                               id,
                                                               props,
                                                               surfaceCollection,
                                                               imagesharp,
                                                               surfacefactory,
                                                               components,
                                                               filesystem);

            return manager;
        }

        private const ulong SurfaceId = 77UL;

        private GpuSurface RetrieveWithType(GpuSurfaceType type, GpuSurfaceType[] disallowed, out GpuSurface stored)
        {
            var manager = SetUpManagerWithFakes(out var surfaceCollection, out _);
            stored = new GpuSurface { Type = type };
            surfaceCollection.Retrieve(SurfaceId).Returns(stored);
            return manager.RetrieveSurface(SurfaceId, disallowed);
        }

        //Surfaces refused for the role

        [Fact]
        public void Claim1_WindowAsSource_ReturnsNull()
        {
            Assert.Null(RetrieveWithType(GpuSurfaceType.SwapChainOutput | GpuSurfaceType.Internal, DisallowedSurfaceTypes.Source, out _));
        }

        [Fact]
        public void Claim1_UserTextureAsStageTarget_ReturnsNull()
        {
            Assert.Null(RetrieveWithType(GpuSurfaceType.Texture | GpuSurfaceType.User, DisallowedSurfaceTypes.StageTarget, out _));
        }

        [Fact]
        public void Claim1_UserTextureAsClearTarget_ReturnsNull()
        {
            Assert.Null(RetrieveWithType(GpuSurfaceType.Texture | GpuSurfaceType.User, DisallowedSurfaceTypes.ClearTarget, out _));
        }

        [Fact]
        public void Claim1_InternalRenderTargetAsSource_ReturnsNull()
        {
            Assert.Null(RetrieveWithType(GpuSurfaceType.RenderTarget | GpuSurfaceType.Internal, DisallowedSurfaceTypes.Source, out _));
        }

        //Surfaces accepted for the role

        [Fact]
        public void Claim1_WindowAsStageTarget_ReturnsSurface()
        {
            var result = RetrieveWithType(GpuSurfaceType.SwapChainOutput | GpuSurfaceType.Internal, DisallowedSurfaceTypes.StageTarget, out var stored);
            Assert.Same(stored, result);
        }

        [Fact]
        public void Claim1_WindowAsClearTarget_ReturnsSurface()
        {
            var result = RetrieveWithType(GpuSurfaceType.SwapChainOutput | GpuSurfaceType.Internal, DisallowedSurfaceTypes.ClearTarget, out var stored);
            Assert.Same(stored, result);
        }

        [Fact]
        public void Claim1_FontTextureAsSource_ReturnsSurface()
        {
            var result = RetrieveWithType(GpuSurfaceType.Texture | GpuSurfaceType.Internal, DisallowedSurfaceTypes.Source, out var stored);
            Assert.Same(stored, result);
        }

        [Fact]
        public void Claim1_UserTextureAsSource_ReturnsSurface()
        {
            var result = RetrieveWithType(GpuSurfaceType.Texture | GpuSurfaceType.User, DisallowedSurfaceTypes.Source, out var stored);
            Assert.Same(stored, result);
        }

        [Fact]
        public void Claim1_UserRenderTargetAsSource_ReturnsSurface()
        {
            var result = RetrieveWithType(GpuSurfaceType.RenderTarget | GpuSurfaceType.User, DisallowedSurfaceTypes.Source, out var stored);
            Assert.Same(stored, result);
        }

        [Fact]
        public void Claim1_UserRenderTargetAsStageTarget_ReturnsSurface()
        {
            var result = RetrieveWithType(GpuSurfaceType.RenderTarget | GpuSurfaceType.User, DisallowedSurfaceTypes.StageTarget, out var stored);
            Assert.Same(stored, result);
        }

        [Fact]
        public void Claim1_UserRenderTargetAsClearTarget_ReturnsSurface()
        {
            var result = RetrieveWithType(GpuSurfaceType.RenderTarget | GpuSurfaceType.User, DisallowedSurfaceTypes.ClearTarget, out var stored);
            Assert.Same(stored, result);
        }

        [Fact]
        public void Claim5_RenderSurfaceWithoutDepthBuffer_KeepsColourAutoClearAndDropsDepthAutoClear()
        {
            var manager = SetUpManagerWithFakes(out _, out var id);
            id.New().Returns(42UL);

            manager.CreateRenderSurface(false, 64, 64, NeoVeldrid.PixelFormat.R8_G8_B8_A8_UNorm, false, true, true, SamplerType.Anisotropic, 1);

            Assert.Contains(42UL, manager.GetAutoClearColourSurfaceIds());
            Assert.DoesNotContain(42UL, manager.GetAutoClearDepthSurfaceIds());
        }

        [Fact]
        public void SurfaceManager_CheckSurfaceCounts_ReturnStubbedFigures()
        {
            var components = Substitute.For<ISystemComponents>();
            var appassembly = Substitute.For<IApplicationAssembly>();
            var fonts = Substitute.For<IFontsAssembly>();
            var surface = Substitute.For<ISurfaceAssembly>();
            var messenger = Substitute.For<IFrameworkMessenger>();
            var id = Substitute.For<IIdGenerator>();
            var props = Substitute.For<IStartupPropertiesCache>();
            var surfaceCollection = Substitute.For<IGpuSurfaceCollection>();
            var imagesharp = Substitute.For<IImageLoader>();
            var surfacefactory = Substitute.For<IGpuSurfaceFactory>();
            var filesystem = Substitute.For<IFileSystem>();

            var userProps = Substitute.For<StartupConfig>();
            userProps.AutoClearMainWindowColourEachFrame = true;
            userProps.AutoClearMainWindowDepthEachFrame = true;
            props.User.Returns(userProps);

            IGpuSurfaceManager manager = new GpuSurfaceManager(appassembly,
                                                               fonts,
                                                               surface,
                                                               messenger,
                                                               id,
                                                               props,
                                                               surfaceCollection,
                                                               imagesharp,
                                                               surfacefactory,
                                                               components,
                                                               filesystem);

            surfaceCollection.CountOfType(GpuSurfaceType.RenderTarget | GpuSurfaceType.User).Returns(6);
            surfaceCollection.CountOfType(GpuSurfaceType.Texture | GpuSurfaceType.User).Returns(4);

            Assert.Equal(10, manager.TotalUserSurfaceCount);
            Assert.Equal(6, manager.UserRenderTargetCount);
            Assert.Equal(4, manager.UserTextureCount);
        }

        [Fact]
        public void SurfaceManager_LoadTextureFromEmbeddedPngCatchesNullOrEmptyString_ThrowsException()
        {
            var manager = SetUpManagerWithFakes();

            Assert.Throws<Yak2DException>(() => { manager.CreateTextureFromEmbeddedResourceInUserApplication(null, ImageFormat.PNG, SamplerType.Anisotropic, true); });
            Assert.Throws<Yak2DException>(() => { manager.CreateTextureFromEmbeddedResourceInUserApplication("", ImageFormat.PNG, SamplerType.Anisotropic, true); });
        }

        [Fact]
        public void SurfaceManager_LoadFontTextureFromEmbeddedPngCatchesNullOrEmptyString_ThrowsException()
        {
            var manager = SetUpManagerWithFakes();

            Assert.Throws<Yak2DException>(() => { manager.CreateFontTextureFromEmbeddedResource(true, null, ImageFormat.PNG, SamplerType.Anisotropic); });
            Assert.Throws<Yak2DException>(() => { manager.CreateFontTextureFromEmbeddedResource(true, "", ImageFormat.PNG, SamplerType.Anisotropic); });
        }

        [Fact]
        public void SurfaceManager_LoadTextureFromPngFileCatchesNullOrEmptyString_ThrowsException()
        {
            var manager = SetUpManagerWithFakes();

            Assert.Throws<Yak2DException>(() => { manager.CreateTextureFromFile(null, ImageFormat.PNG, SamplerType.Anisotropic, true); });
            Assert.Throws<Yak2DException>(() => { manager.CreateTextureFromFile("", ImageFormat.PNG, SamplerType.Anisotropic, true); });
        }

        [Fact]
        public void SurfaceManager_LoadFontTextureFromPngFileCatchesNullOrEmptyString_ThrowsException()
        {
            var manager = SetUpManagerWithFakes();

            Assert.Throws<Yak2DException>(() => { manager.CreateFontTextureFromFile(null, ImageFormat.PNG, SamplerType.Anisotropic); });
            Assert.Throws<Yak2DException>(() => { manager.CreateFontTextureFromFile("", ImageFormat.PNG, SamplerType.Anisotropic); });
        }
    }
}