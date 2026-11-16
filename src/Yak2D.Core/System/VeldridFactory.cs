using System;
using System.Collections.Generic;
using System.Text;
using NeoVeldrid;
using NeoVeldrid.Utilities;
using NeoVeldrid.SPIRV;
using Yak2D.Internal;

namespace Yak2D.Core
{
    public class VeldridFactory : IFactory
    {
        public DisposeCollectorResourceFactory RawFactory { get; private set; }

        //The DisposeCollector never forgets a resource, even once it is disposed. We track what we create so that
        //disposed resources can be removed from it (PruneDisposed), keeping it bounded at roughly 2 x live + 256
        private const int MinimumPruneThreshold = 256;

        private readonly List<IDisposable> _tracked = new List<IDisposable>();
        private int _pruneThreshold = MinimumPruneThreshold;

        public VeldridFactory(DisposeCollectorResourceFactory factory)
        {
            RawFactory = factory;
        }

        private T Track<T>(T resource) where T : class, IDisposable
        {
            if (resource != null)
            {
                _tracked.Add(resource);

                if (_tracked.Count > _pruneThreshold)
                {
                    PruneDisposed();
                }
            }

            return resource;
        }

        internal void PruneDisposed()
        {
            var collector = RawFactory?.DisposeCollector;

            for (var n = _tracked.Count - 1; n >= 0; n--)
            {
                var resource = _tracked[n];
                if (IsResourceDisposed(resource))
                {
                    collector?.Remove(resource);
                    _tracked.RemoveAt(n);
                }
            }

            _pruneThreshold = Math.Max(MinimumPruneThreshold, 2 * _tracked.Count);
        }

        private static bool IsResourceDisposed(IDisposable resource)
        {
            switch (resource)
            {
                case DeviceBuffer x: return x.IsDisposed;
                case Texture x: return x.IsDisposed;
                case TextureView x: return x.IsDisposed;
                case Sampler x: return x.IsDisposed;
                case ResourceLayout x: return x.IsDisposed;
                case ResourceSet x: return x.IsDisposed;
                case Framebuffer x: return x.IsDisposed;
                case Pipeline x: return x.IsDisposed;
                case Shader x: return x.IsDisposed;
                case CommandList x: return x.IsDisposed;
                default: return false; //Unknown types are treated as live
            }
        }

        public DeviceBuffer CreateBuffer(BufferDescription bufferDescription) => Track(RawFactory?.CreateBuffer(bufferDescription));

        public CommandList CreateCommandList() => Track(RawFactory?.CreateCommandList());

        public Framebuffer CreateFramebuffer(FramebufferDescription framebufferDescription) => Track(RawFactory?.CreateFramebuffer(framebufferDescription));

        public Pipeline CreateGraphicsPipeline(GraphicsPipelineDescription pipelineDescription) => Track(RawFactory?.CreateGraphicsPipeline(pipelineDescription));

        public ResourceLayout CreateResourceLayout(ResourceLayoutDescription resourceLayoutDescription) => Track(RawFactory?.CreateResourceLayout(resourceLayoutDescription));

        public ResourceSet CreateResourceSet(ResourceSetDescription resourceSetDescription) => Track(RawFactory?.CreateResourceSet(resourceSetDescription));

        public Sampler CreateSampler(SamplerDescription samplerDescription) => Track(RawFactory?.CreateSampler(samplerDescription));

        public Shader CreateShader(ShaderDescription shaderDescription) => Track(RawFactory?.CreateShader(shaderDescription));

        public Shader CreateShaderCompileFromSpirv(ShaderDescription shaderDescription)
        {
            var stage = shaderDescription.Stage;

            if (stage == ShaderStages.Geometry || stage == ShaderStages.None || stage == ShaderStages.TessellationControl || stage == ShaderStages.TessellationEvaluation)
            {
                throw new Yak2DException("Unable to compile SPIRV shader - unsupported shader stage", new ArgumentException());
            }

            if (stage == ShaderStages.Compute)
            {
                return Track(RawFactory?.CreateFromSpirv(shaderDescription));
            }

            var otherStage = stage == ShaderStages.Vertex ? ShaderStages.Fragment : ShaderStages.Vertex;
            var otherShaderDescription = new ShaderDescription
            {
                Debug = false,
                EntryPoint = "main",
                Stage = otherStage,
                ShaderBytes = GenerateValidUnusedShaderBytes(otherStage)
            };

            var shaders = RawFactory?.CreateFromSpirv(stage == ShaderStages.Vertex ? shaderDescription : otherShaderDescription,
                                                      stage == ShaderStages.Vertex ? otherShaderDescription : shaderDescription);

            if (shaders == null)
            {
                return null;
            }

            var requestedIndex = stage == ShaderStages.Vertex ? 0 : 1;
            var requested = shaders[requestedIndex];
            var unused = shaders[1 - requestedIndex];

            //The partner stage was only compiled so the SPIRV cross-compile has a valid pair. It is not used, so dispose it
            unused?.Dispose();

            //Both are tracked so the disposed partner is pruned from the DisposeCollector
            Track(unused);
            return Track(requested);
        }

        private byte[] GenerateValidUnusedShaderBytes(ShaderStages stage)
        {
            switch (stage)
            {
                case ShaderStages.Vertex:
                    var vertexCode = @"
                        #version 450
                        layout(location = 0) in vec2 Position;
                        layout(location = 1) in vec4 Color;
                        layout(location = 0) out vec4 fsin_Color;
                        void main()
                        {
                            gl_Position = vec4(Position, 0, 1);
                            fsin_Color = Color;
                        }";
                    return Encoding.UTF8.GetBytes(vertexCode);
                case ShaderStages.Fragment:
                    var fragmentCode = @"
                        #version 450
                        layout(location = 0) in vec4 fsin_Color;
                        layout(location = 0) out vec4 fsout_Color;
                        void main()
                        {
                            fsout_Color = fsin_Color;
                        }";
                    return Encoding.UTF8.GetBytes(fragmentCode);
            }

            return null;
        }

        public Texture CreateTexture(TextureDescription textureDescription) => Track(RawFactory?.CreateTexture(textureDescription));

        public TextureView CreateTextureView(Texture texture) => Track(RawFactory?.CreateTextureView(texture));

        public void DisposeAll()
        {
            RawFactory?.DisposeCollector.DisposeAll();
            _tracked.Clear();
            _pruneThreshold = MinimumPruneThreshold;
        }
    }
}