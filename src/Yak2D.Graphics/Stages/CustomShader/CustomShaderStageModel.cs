using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;
using NeoVeldrid;
using Yak2D.Internal;

namespace Yak2D.Graphics
{
    public class CustomShaderStageModel : ICustomShaderStageModel
    {
        //Public accessor properties and methods used by Renderer
        public Pipeline Pipeline { get; private set; }
        public int NumberUserUniforms => _userUniformDescriptions.Length;
        public ShaderUniformType UserUniformType(int index)
        {
            if (InRange(index))
            {
                return _userUniformDescriptions[index].UniformType;
            }

            _frameworkMessenger.Report("Shader uniform Type requested outside of uniform array, returning data");
            return ShaderUniformType.Data;
        }

        public string UserUniformName(int index)
        {
            if (InRange(index))
            {
                return _userUniformDescriptions[index].Name;
            }

            _frameworkMessenger.Report("Shader uniform Name requested outside of uniform array, returning empty string");
            return "";
        }

        public ResourceSet UserUniformResourceSet(int index)
        {
            if (InRange(index))
            {
                return _uniformBuffers[index].ResouceSet;
            }

            _frameworkMessenger.Report("Shader uniform ResourceSet requested outside of uniform array, returning null");
            return null;
        }

        //Name look up included to aid user value setting via uniform name
        public ResourceSet UserUniformResourceSet(string name)
        {
            if (_uniformBufferNameLookup.ContainsKey(name))
            {
                return _uniformBuffers[_uniformBufferNameLookup[name]].ResouceSet;
            }

            //Part of user control path, throwing exception
            throw new Yak2DException(string.Concat("Invalid Uniform Index requested: ", name, " from Custom Shader"));
        }

        private bool InRange(int index)
        {
            return index >= 0 && index < _userUniformDescriptions.Length;
        }

        private readonly IFrameworkMessenger _frameworkMessenger;
        private readonly ISystemComponents _systemComponents;
        private readonly IShaderLoader _shaderLoader;
        private readonly IPipelineFactory _pipelineFactory;
        private readonly IBlendStateConverter _blendStateConverter;
        private readonly string _fragmentShaderFilename;
        private readonly AssetSourceEnum _shaderFileAssetType;
        private readonly ShaderUniformDescription[] _userUniformDescriptions;
        private readonly BlendState _blendState;
        private readonly bool _useSpirvCompile;

        private const int MaxTextureUniforms = 4;

        private UniformBuffer[] _uniformBuffers;
        //Per uniform index, alongside _uniformBuffers: the resource layout made for each data uniform (kept so it
        //can be disposed), and the latest bytes set by the user, uploaded in Update when dirty
        private ResourceLayout[] _uniformLayouts;
        private byte[][] _pendingUniformBytes;
        private bool[] _uniformDirty;
        private Dictionary<string, int> _uniformBufferNameLookup;
        private ShaderPackage _shaderPackage;

        public void SendToRenderStage(IRenderStageVisitor visitor, CommandList cl, RenderCommandQueueItem command) => visitor.DispatchToRenderStage(this, cl, command);
        public void CacheInstanceInVisitor(IRenderStageVisitor visitor) => visitor.CacheStageModel(this);

        public CustomShaderStageModel(IFrameworkMessenger frameworkMessenger,
                                 ISystemComponents systemComponents,
                                 IShaderLoader shaderLoader,
                                 IPipelineFactory pipelineFactory,
                                 IBlendStateConverter blendStateConverter,
                                 string fragmentShaderFilename,
                                 AssetSourceEnum shaderFileAssetType,
                                 ShaderUniformDescription[] userUniformDescriptions,
                                 BlendState blendState, 
                                 bool userSpirvCompile)
        {
            _frameworkMessenger = frameworkMessenger;
            _systemComponents = systemComponents;
            _shaderLoader = shaderLoader;
            _pipelineFactory = pipelineFactory;
            _blendStateConverter = blendStateConverter;
            _fragmentShaderFilename = fragmentShaderFilename;
            _shaderFileAssetType = shaderFileAssetType;
            _userUniformDescriptions = userUniformDescriptions;
            _blendState = blendState;
            _useSpirvCompile = userSpirvCompile;

            Initialise();
        }

        private void Initialise()
        {
            //Reject the description before creating anything. Skipping a texture uniform would leave the pipeline
            //with fewer resource sets than NumberUserUniforms and shift every later binding
            var textureCount = 0;
            foreach (var desc in _userUniformDescriptions)
            {
                if (desc.UniformType == ShaderUniformType.Texture)
                {
                    textureCount++;
                }
            }
            if (textureCount > MaxTextureUniforms)
            {
                throw new Yak2DException("Custom shader stages support at most 4 texture uniforms");
            }

            var numUniforms = _userUniformDescriptions.Length;
            _uniformBuffers = new UniformBuffer[numUniforms];
            _uniformLayouts = new ResourceLayout[numUniforms];
            _pendingUniformBytes = new byte[numUniforms][];
            _uniformDirty = new bool[numUniforms];
            _uniformBufferNameLookup = new Dictionary<string, int>();

            CreateShaders();
            CreatePipeline();
        }

        private void CreateShaders()
        {
            //Vertex layout is the same for all custom shaders
            var vertexLayout = new VertexLayoutDescription
            (
                16,
                0,
                new VertexElementDescription[]
                {
                    new VertexElementDescription("Position", VertexElementFormat.Float2, VertexElementSemantic.Position),
                    new VertexElementDescription("VTex", VertexElementFormat.Float2, VertexElementSemantic.TextureCoordinate)
                }
            );

            //Build up the uniform descriptions & create buffers where required
            var uniformDescriptions = new List<ResourceLayoutElementDescription[]>();

            var numUniforms = _userUniformDescriptions.Length;

            for (var n = 0; n < numUniforms; n++)
            {
                var desc = _userUniformDescriptions[n];

                switch (desc.UniformType)
                {
                    case ShaderUniformType.Texture:
                        //Element order is fixed: texture at binding 0, sampler at binding 1, because every surface's
                        //resource set is built that way (GpuSurfaceFactory.GenerateCachedTextureLayout). Only the names
                        //depend on the path. NeoVeldrid's OpenGL backend binds a texture by looking up the element's name
                        //as a GLSL uniform. A SPIR-V cross-compiled combined sampler is named after the texture
                        //(Texture_<Name>), so on the SPIR-V path the TextureReadOnly element must carry that name.
                        //Precompiled OpenGL shaders declare 'uniform sampler2D Sampler_<Name>', so the precompiled path
                        //keeps Sampler_<Name> (texture) / Texture_<Name> (sampler)
                        var textureElementName = string.Concat(_useSpirvCompile ? "Texture_" : "Sampler_", desc.Name);
                        var samplerElementName = string.Concat(_useSpirvCompile ? "Sampler_" : "Texture_", desc.Name);
                        uniformDescriptions.Add(
                            new ResourceLayoutElementDescription[]
                            {
                                new ResourceLayoutElementDescription(textureElementName, ResourceKind.TextureReadOnly, ShaderStages.Fragment),
                                new ResourceLayoutElementDescription(samplerElementName, ResourceKind.Sampler, ShaderStages.Fragment)
                            }
                        );
                        break;
                    case ShaderUniformType.Data:
                        var description = new ResourceLayoutElementDescription[]
                        {
                            new ResourceLayoutElementDescription(desc.Name, ResourceKind.UniformBuffer, ShaderStages.Fragment)
                        };
                        uniformDescriptions.Add(description);
                        var buffer = CreateUniformBuffer(description, desc, out var resourceLayout);
                        _uniformBuffers[n] = buffer;
                        _uniformLayouts[n] = resourceLayout;
                        _uniformBufferNameLookup.Add(desc.Name, n);
                        break;
                }
            }

            var vertexShaderFileName = "Vertex2D";

            if (_useSpirvCompile)
            {
                //Different Vertex Shaders account for differences in backend (incl. Texcoord origin)
                switch (_systemComponents.Device.BackendType)
                {
                    case GraphicsApi.Direct3D11:
                    case GraphicsApi.Metal:
                        vertexShaderFileName = "Vertex2D-TcTopLeft";
                        break;
                    case GraphicsApi.Vulkan:
                    case GraphicsApi.OpenGL:
                        vertexShaderFileName = "Vertex2D-TcBottomLeft";
                        break;
                    case GraphicsApi.OpenGLES:
                    case GraphicsApi.SystemDefault:
                        throw new Yak2DException("Type is either unsupported or erroneously stored as system default");
                }
            }

            _shaderPackage = _shaderLoader.CreateShaderPackage(vertexShaderFileName,
                                                               AssetSourceEnum.Embedded,
                                                               _fragmentShaderFilename,
                                                               _shaderFileAssetType,
                                                               vertexLayout,
                                                               uniformDescriptions.ToArray(),
                                                               _useSpirvCompile,
                                                               _useSpirvCompile);
        }

        private UniformBuffer CreateUniformBuffer(ResourceLayoutElementDescription[] description, ShaderUniformDescription desc, out ResourceLayout resourceLayout)
        {
            var buffer = _systemComponents.Factory.CreateBuffer(new BufferDescription(desc.SizeInBytes, BufferUsage.UniformBuffer | BufferUsage.Dynamic));

            resourceLayout = _systemComponents.Factory.CreateResourceLayout(
                new ResourceLayoutDescription(
                    description
                )
            );

            var resourceSet = _systemComponents.Factory.CreateResourceSet(
                new ResourceSetDescription(resourceLayout, buffer)
            );

            return new UniformBuffer
            {
                Name = desc.Name,
                Buffer = buffer,
                ResouceSet = resourceSet
            };
        }

        private void CreatePipeline()
        {
            Pipeline = _pipelineFactory.CreateAPipeline(_shaderPackage.UniformResourceLayout,
                                                        _shaderPackage.Description,
                                                        _systemComponents.Device.SwapchainFramebufferOutputDescription,
                                                        _blendStateConverter.Convert(_blendState),
                                                        false);
        }

        public void SetUniformValue<T>(string uniformName, T data) where T : unmanaged
        {
            if (_uniformBufferNameLookup.ContainsKey(uniformName))
            {
                //Deferred to Update: the Dynamic buffer may still be read by the previous frame here
                //sizeof(T) bytes, as the old UpdateBuffer(ref T) call wrote
                StorePendingUniformBytes(_uniformBufferNameLookup[uniformName], MemoryMarshal.AsBytes(new ReadOnlySpan<T>(ref data)));
            }
            else
            {
                _frameworkMessenger.Report("Error: invalid uniform string name when trying to update custom shader uniform data");
            }
        }

        public void SetUniformValue<T>(string uniformName, T[] dataArray) where T : unmanaged
        {
            if (_uniformBufferNameLookup.ContainsKey(uniformName))
            {
                //Deferred to Update: the Dynamic buffer may still be read by the previous frame here
                //sizeof(T) * length bytes, as the old UpdateBuffer(T[]) call wrote
                StorePendingUniformBytes(_uniformBufferNameLookup[uniformName], MemoryMarshal.AsBytes(dataArray.AsSpan()));
            }
            else
            {
                _frameworkMessenger.Report("Error: invalid uniform string name when trying to update custom shader uniform data");
            }
        }

        private void StorePendingUniformBytes(int index, ReadOnlySpan<byte> bytes)
        {
            var pending = _pendingUniformBytes[index];
            if (pending == null || pending.Length != bytes.Length)
            {
                pending = new byte[bytes.Length];
                _pendingUniformBytes[index] = pending;
            }
            bytes.CopyTo(pending);
            _uniformDirty[index] = true;
        }

        public void DestroyResources()
        {
            //Resource sets and pipeline first, then what they reference
            if (_uniformBuffers != null)
            {
                foreach (var uniform in _uniformBuffers)
                {
                    uniform?.ResouceSet?.Dispose();
                }
            }
            Pipeline?.Dispose();

            if (_uniformBuffers != null)
            {
                foreach (var uniform in _uniformBuffers)
                {
                    uniform?.Buffer?.Dispose();
                }
            }

            if (_uniformLayouts != null)
            {
                foreach (var layout in _uniformLayouts)
                {
                    layout?.Dispose();
                }
            }

            //The shader loader creates new shaders and layouts per package (no cache), so the stage owns them
            var shaders = _shaderPackage?.Description.Shaders;
            if (shaders != null)
            {
                foreach (var shader in shaders)
                {
                    shader?.Dispose();
                }
            }

            var packageLayouts = _shaderPackage?.UniformResourceLayout;
            if (packageLayouts != null)
            {
                foreach (var layout in packageLayouts)
                {
                    layout?.Dispose();
                }
            }
        }

        //Graphics.Render runs stage Update after the previous frame has completed, so dirty uniforms upload here
        public void Update(float seconds)
        {
            for (var n = 0; n < _uniformDirty.Length; n++)
            {
                if (!_uniformDirty[n])
                {
                    continue;
                }

                _uniformDirty[n] = false;

                var bytes = _pendingUniformBytes[n];
                if (bytes == null || bytes.Length == 0)
                {
                    continue;
                }

                _systemComponents.Device.UpdateBuffer(_uniformBuffers[n].Buffer, 0, bytes);
            }
        }
    }
}