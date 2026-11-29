using System;
using Yak2D.Internal;

namespace Yak2D.Core
{
    public class Backend : IBackend
    {
        private readonly ISystemComponents _systemComponents;
        private readonly IResourceReinitialiser _systemResourcesReinitialiser;
        private readonly IGraphics _graphics;

        public GraphicsApi GraphicsApi { get => _systemComponents.GraphicsApi; }

        public Backend(ISystemComponents systemComponents, IResourceReinitialiser systemResourcesReinitialiser, IGraphics graphics)
        {
            _systemComponents = systemComponents;
            _systemResourcesReinitialiser = systemResourcesReinitialiser;
            _graphics = graphics;
        }

        public bool IsGraphicsApiSupported(GraphicsApi api)
        {
            return _systemComponents.IsGraphicsApiSupported(api);
        }

        public void SetGraphicsApi(GraphicsApi api)
        {
            //Do not tear the device down under an in-flight present. On timeout, carry on as before
            _graphics.WaitForRenderingToComplete(TimeSpan.FromSeconds(1));

            _systemComponents.SetGraphicsApi(api, _systemResourcesReinitialiser.ReInitialise);
        }
    }
}
