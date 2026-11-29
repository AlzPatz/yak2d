using System;
using NeoVeldrid;
using Yak2D.Internal;
using Yak2D.Utility;

namespace Yak2D.Surface
{
    public class GpuSurfaceFactory : IGpuSurfaceFactory
    {
        private const int MAXIMUM_ANISTROPHY = 8;

        private readonly IFrameworkMessenger _frameworkMessenger;
        private readonly ISystemComponents _components;

        private ResourceLayout _cachedTextureResourceLayout;

        private Sampler _anisotropicSamplerWrap;
        private Sampler _anisotropicSamplerMirror;
        private Sampler _linearSamplerWrap;
        private Sampler _linearSamplerMirror;
        private Sampler _pointSamplerWrap;
        private Sampler _pointSamplerMirror;
        private Sampler _pointMagLinearMinSamplerWrap;
        private Sampler _pointMagLinearMinSamplerMirror;

        public GpuSurfaceFactory(IFrameworkMessenger frameworkMessenger, ISystemComponents components)
        {
            _frameworkMessenger = frameworkMessenger;
            _components = components;

            GenerateTextureSamplers();
            GenerateCachedTextureLayout();
        }

        private void GenerateTextureSamplers()
        {
            _anisotropicSamplerWrap = GenerateTextureSampler(TextureCoordinateMode.Wrap, SamplerFilter.Anisotropic);
            _anisotropicSamplerMirror = GenerateTextureSampler(TextureCoordinateMode.Mirror, SamplerFilter.Anisotropic);
            _linearSamplerWrap = GenerateTextureSampler(TextureCoordinateMode.Wrap, SamplerFilter.MinLinear_MagLinear_MipLinear);
            _linearSamplerMirror = GenerateTextureSampler(TextureCoordinateMode.Mirror, SamplerFilter.MinLinear_MagLinear_MipLinear);
            _pointSamplerWrap = GenerateTextureSampler(TextureCoordinateMode.Wrap, SamplerFilter.MinPoint_MagPoint_MipPoint);
            _pointSamplerMirror = GenerateTextureSampler(TextureCoordinateMode.Mirror, SamplerFilter.MinPoint_MagPoint_MipPoint);
            _pointMagLinearMinSamplerWrap = GenerateTextureSampler(TextureCoordinateMode.Wrap, SamplerFilter.MinLinear_MagPoint_MipLinear);
            _pointMagLinearMinSamplerMirror = GenerateTextureSampler(TextureCoordinateMode.Mirror, SamplerFilter.MinLinear_MagPoint_MipLinear);
        }

        private Sampler GenerateTextureSampler(TextureCoordinateMode texCoordMode, SamplerFilter samplerFilter)
        {
            //Default to linear if not supported
            if (samplerFilter == SamplerFilter.Anisotropic && !_components.Device.SamplerAnisotropy)
            {
                samplerFilter = SamplerFilter.MinLinear_MagLinear_MipLinear;
            }

            SamplerAddressMode samplerAddressMode = SamplerAddressMode.Wrap;
            switch (texCoordMode)
            {
                case TextureCoordinateMode.Mirror:
                    samplerAddressMode = SamplerAddressMode.Mirror;
                    break;
                case TextureCoordinateMode.Wrap:
                    samplerAddressMode = SamplerAddressMode.Wrap;
                    break;
            }

            return _components.Factory.CreateSampler(new SamplerDescription(
                samplerAddressMode,
                samplerAddressMode,
                samplerAddressMode,
                samplerFilter,
                null,
                MAXIMUM_ANISTROPHY,
                0, 0, 0,
                SamplerBorderColor.TransparentBlack
            ));
        }

        private void GenerateCachedTextureLayout()
        {
            _cachedTextureResourceLayout = _components.Factory.CreateResourceLayout(
                new ResourceLayoutDescription(
                new ResourceLayoutElementDescription("Sampler", ResourceKind.TextureReadOnly, ShaderStages.Fragment),
                new ResourceLayoutElementDescription("Texture", ResourceKind.Sampler, ShaderStages.Fragment)
                )
            );
        }

        //Internal (not private) so Yak2D.Tests can assert on it directly
        internal (Sampler wrap, Sampler mirror) SamplersFor(SamplerType samplerType)
        {
            switch (samplerType)
            {
                case SamplerType.Anisotropic:
                    return (_anisotropicSamplerWrap, _anisotropicSamplerMirror);
                case SamplerType.Linear:
                    return (_linearSamplerWrap, _linearSamplerMirror);
                case SamplerType.Point:
                    return (_pointSamplerWrap, _pointSamplerMirror);
                case SamplerType.PointMagLinearMin:
                    return (_pointMagLinearMinSamplerWrap, _pointMagLinearMinSamplerMirror);
                default:
                    throw new Yak2DException(string.Concat("Internal Framework Exception: GpuSurfaceFactory, unhandled SamplerType: ", samplerType.ToString()));
            }
        }

        public GpuSurface CreateGpuSurfaceFromTexture(Texture texture,
                                                      bool isFrameworkInternal,
                                                      bool isFontTexture,
                                                      SamplerType samplerType)
        {
            if (texture == null)
            {
                throw new Yak2DException("Internal Framework Exception: GpuSurfaceFactory passed a null Veldrid Texture", new ArgumentNullException("texture"));
            }

            var view = _components.Factory.CreateTextureView(texture);

            var (wrap, mirror) = SamplersFor(samplerType);

            var resourceSet_Wrap = _components.Factory.CreateResourceSet(new ResourceSetDescription(
               _cachedTextureResourceLayout,
               view,
               wrap
            ));

            var resourceSet_Mirror = _components.Factory.CreateResourceSet(new ResourceSetDescription(
                _cachedTextureResourceLayout,
                view,
                mirror
            ));

            return new GpuSurface
            {
                //Note Surfaces related to USER FONTS are also tagged as internal. This is so their destruction is related to
                //The FONT item and not caught up in any DestroyAllUserSurfaces type calls (that being reserved for TEXTURES and RENDERTARGETS
                Type = GpuSurfaceType.Texture | (isFrameworkInternal ? GpuSurfaceType.Internal : isFontTexture ? GpuSurfaceType.Internal : GpuSurfaceType.User),
                Texture = texture,
                TextureView = view,
                Framebuffer = null,
                ResourceSet_TexWrap = resourceSet_Wrap,
                ResourceSet_TexMirror = resourceSet_Mirror
            };
        }

        public GpuSurface CreateGpuSurface(bool isFrameworkInternal,
                                           uint width,
                                           uint height,
                                           PixelFormat pixelFormat,
                                           bool hasDepthBuffer,
                                           SamplerType samplerType,
                                           uint numberMipLevels,
                                           bool isGpuToCpuStagingTexture)
        {
            if (width == 0 || height == 0)
            {
                throw new Yak2DException("Internal Framework Exception: GpuSurfaceFactory, texture size must be non 0");
            }

            if(numberMipLevels == 0)
            {
                numberMipLevels = 1;
            }

            //Render target colour and depth textures are both single-sample until MSAA render targets are supported:
            //a framebuffer can't mix sample counts, and every stage binds the colour texture as a sampled texture
            var texture = _components.Factory.CreateTexture(TextureDescription.Texture2D(
                        width,
                        height,
                        numberMipLevels,
                        1,
                        pixelFormat,
                        isGpuToCpuStagingTexture ? TextureUsage.Staging : TextureUsage.RenderTarget | TextureUsage.Sampled,
                        NeoVeldrid.TextureSampleCount.Count1
                        ));

            var view = isGpuToCpuStagingTexture ? null : _components.Factory.CreateTextureView(texture);

            var depthStencil = hasDepthBuffer ?
                            _components.Factory.CreateTexture(TextureDescription.Texture2D(
                                width, height, 1, 1, PixelFormat.R16_UNorm, TextureUsage.DepthStencil, NeoVeldrid.TextureSampleCount.Count1
                            )) : null;

            var buffer = isGpuToCpuStagingTexture ? null : _components.Factory.CreateFramebuffer(new FramebufferDescription(hasDepthBuffer ? depthStencil : null, texture));

            var (wrap, mirror) = SamplersFor(samplerType);

            var resourceSet_wrap = isGpuToCpuStagingTexture ? null : _components.Factory.CreateResourceSet(new ResourceSetDescription(
                _cachedTextureResourceLayout,
                view,
                wrap
             ));

            var resourceSet_mirror = isGpuToCpuStagingTexture ? null : _components.Factory.CreateResourceSet(new ResourceSetDescription(
                _cachedTextureResourceLayout,
                view,
                mirror
            ));

            return new GpuSurface
            {
                Type = isFrameworkInternal ? GpuSurfaceType.RenderTarget | GpuSurfaceType.Internal : GpuSurfaceType.RenderTarget | GpuSurfaceType.User,
                Texture = texture,
                TextureView = view,
                Framebuffer = buffer,
                DepthTexture = depthStencil,
                ResourceSet_TexWrap = resourceSet_wrap,
                ResourceSet_TexMirror = resourceSet_mirror
            };
        }

        public GpuSurface CreateSurfaceFromSwapChainOutputBuffer(Framebuffer framebuffer)
        {
            if (framebuffer == null)
            {
                throw new Yak2DException("Internal Framework Exception: GpuSurfaceFactory, null framebuffer passed to creatre surface");
            }

            return new GpuSurface
            {
                Type = GpuSurfaceType.SwapChainOutput | GpuSurfaceType.Internal,
                Texture = null,
                TextureView = null,
                Framebuffer = framebuffer,
                ResourceSet_TexWrap = null,
                ResourceSet_TexMirror = null
            };
        }

        public void ReCreateCachedObjects()
        {
            GenerateTextureSamplers();
            GenerateCachedTextureLayout();
        }
    }
}