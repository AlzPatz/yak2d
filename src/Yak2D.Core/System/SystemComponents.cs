using System;
using NeoVeldrid;
using Yak2D.Internal;
using Yak2D.Utility;
using NeoVeldrid.StartupUtilities;
using NeoVeldrid.Utilities;

namespace Yak2D.Core
{
    public class SystemComponents : ISystemComponents
    {
        static SystemComponents()
        {
            //Before SDL2, shaderc or spirv-cross load: Silk.NET 2.23 never searches runtimes/linux-x64/native on Ubuntu
            SilkNativeLibraryPaths.Register();
        }

        public GraphicsApi GraphicsApi { get => Device.BackendType; }
        public bool CurrentlyReinitialisingDevices { get; private set; }

        public IWindow Window { get; private set; }
        public IDevice Device { get; private set; }
        public IFactory Factory { get; private set; }

        public TexturePixelFormat SwapChainFramebufferPixelFormat { get; private set; }
        public Internal.TextureSampleCount SwapChainFramebufferSampleCount { get; private set; }

        private readonly IFrameworkMessenger _frameworkMessenger;
        private readonly IApplicationMessenger _applicationMessenger;

        private readonly StartupConfig _userStartupProperties;

        private bool _vsync;

        public SystemComponents(IStartupPropertiesCache defaultPropertiesCache,
                                IFrameworkMessenger frameworkMessenger,
                                IApplicationMessenger applicationMessenger)
        {
            _frameworkMessenger = frameworkMessenger;
            _applicationMessenger = applicationMessenger;
            _frameworkMessenger.Report("NeoVeldrid Components Initialising...");

            _userStartupProperties = defaultPropertiesCache.User;

            _vsync = _userStartupProperties.SyncToVerticalBlank;

            if (!AttemptToCreateGraphicsDevice(_userStartupProperties.PreferredGraphicsApi, _userStartupProperties.AvoidVulkanWherePossible))
            {
                throw new Yak2DException("Error -> Unable to create suitable graphics device for system. None of the framework backeneds are supported on this platform");
            }
        }

        private bool AttemptToCreateGraphicsDevice(GraphicsApi preferredGraphicsApi, bool avoidVulkanWherePossible)
        {
            _frameworkMessenger.Report("Graphics API Requested: " + preferredGraphicsApi);

            GraphicsBackend backend;
            try
            {
                backend = ChooseBackend(preferredGraphicsApi,
                                        avoidVulkanWherePossible,
                                        NeoVeldridStartup.GetPlatformDefaultBackend(),
                                        GraphicsDevice.IsBackendSupported);
            }
            catch (Yak2DException)
            {
                return false;
            }

            CreateGraphicsDevice(backend);
            return true;
        }

        internal static bool IsApiSupported(GraphicsApi api, System.Func<GraphicsBackend, bool> isBackendSupported)
        {
            //These have no framework backend (Metal is currently disabled)
            if (api == GraphicsApi.SystemDefault || api == GraphicsApi.Metal)
            {
                return false;
            }

            var b = GraphicsApiConverter.ConvertApiToVeldridGraphicsBackend(api);
            return GraphicsApiConverter.AllCurrentlySupportedFrameworkBackends.Contains(b) && isBackendSupported(b);
        }

        internal static GraphicsBackend ChooseBackend(GraphicsApi preferred, bool avoidVulkanWherePossible, GraphicsBackend platformDefault, System.Func<GraphicsBackend, bool> isBackendSupported)
        {
            var backends = GraphicsApiConverter.AllCurrentlySupportedFrameworkBackends;

            //An explicitly requested supported API wins. If Vulkan is specifically requested, it is not avoided even if the flag is set
            if (IsApiSupported(preferred, isBackendSupported))
            {
                return GraphicsApiConverter.ConvertApiToVeldridGraphicsBackend(preferred);
            }

            //SystemDefault, an API with no backend (Metal), or an unsupported explicit API: use the system default logic
            if (!(avoidVulkanWherePossible && platformDefault == GraphicsBackend.Vulkan) &&
                backends.Contains(platformDefault) &&
                isBackendSupported(platformDefault))
            {
                return platformDefault;
            }

            foreach (var backend in backends)
            {
                if (avoidVulkanWherePossible && backend == GraphicsBackend.Vulkan)
                {
                    continue;
                }

                if (isBackendSupported(backend))
                {
                    return backend;
                }
            }

            //Vulkan as the last resort when avoiding it
            if (avoidVulkanWherePossible && backends.Contains(GraphicsBackend.Vulkan) && isBackendSupported(GraphicsBackend.Vulkan))
            {
                return GraphicsBackend.Vulkan;
            }

            throw new Yak2DException("Unable to choose a graphics backend: none of the framework backends are supported on this platform");
        }

        private void CreateGraphicsDevice(GraphicsBackend backend)
        {
            var windowInfo = new WindowCreateInfo();

            if (Window != null)
            {
                windowInfo.WindowTitle = Window.RawWindow.Title;
                windowInfo.X = Window.RawWindow.X;
                windowInfo.Y = Window.RawWindow.Bounds.Top; //RawWindow.Window.Y
                windowInfo.WindowWidth = Window.RawWindow.Width;
                windowInfo.WindowHeight = Window.RawWindow.Height;
                windowInfo.WindowInitialState = Window.RawWindow.WindowState;
            }
            else
            {
                windowInfo.WindowTitle = _userStartupProperties.WindowTitle;
                windowInfo.X = _userStartupProperties.WindowPositionX;
                windowInfo.Y = _userStartupProperties.WindowPositionY;
                windowInfo.WindowWidth = _userStartupProperties.WindowWidth;
                windowInfo.WindowHeight = _userStartupProperties.WindowHeight;
                windowInfo.WindowInitialState = WindowStateConverter.ConvertDisplayStateToVeldridWindowState(_userStartupProperties.WindowState);
            }

            Window = new SdlWindow(NeoVeldridStartup.CreateWindow(ref windowInfo));

            Window.Resizable = _userStartupProperties.WindowIsResizable;

            var isDebug = false;

#if DEBUG
            isDebug = true;
#endif 

            var options = new GraphicsDeviceOptions(debug: isDebug,
                                                    swapchainDepthFormat: PixelFormat.R16_UNorm,
                                                    syncToVerticalBlank: _vsync,
                                                    resourceBindingModel: ResourceBindingModel.Improved);

            Device = new VeldridDevice(NeoVeldridStartup.CreateGraphicsDevice(Window.RawWindow, options, backend));

            Factory = new VeldridFactory(new DisposeCollectorResourceFactory(Device.RawVeldridDevice.ResourceFactory));

            RecordSwapChainBackBufferFormats();

            _frameworkMessenger.Report("Graphics API Chosen: " + Device.BackendType.ToString());
        }

        internal static void MoveWindowHandlers(IWindow from, IWindow to)
        {
            to.Closed = from.Closed;
            to.Resized = from.Resized;
            to.FocusLost = from.FocusLost;
            to.FocusGained = from.FocusGained;
            to.Closing = from.Closing;

            from.Closed = null;
            from.Resized = null;
            from.FocusLost = null;
            from.FocusGained = null;
            from.Closing = null;
        }

        private void RecordSwapChainBackBufferFormats()
        {
            SwapChainFramebufferPixelFormat = TexturePixelFormatConverter.ConvertVeldridToYak(Device.SwapchainFramebufferOutputDescription.ColorAttachments[0].Format);
            SwapChainFramebufferSampleCount = TextureSampleCountConverter.ConvertVeldridToYak(Device.SwapchainFramebufferOutputDescription.SampleCount);
        }

        public bool IsGraphicsApiSupported(GraphicsApi api)
        {
            return IsApiSupported(api, GraphicsDevice.IsBackendSupported);
        }

        public void SetGraphicsApi(GraphicsApi api, Action systemPreAppReinitialisation)
        {
            if (api != GraphicsApi.SystemDefault && !IsGraphicsApiSupported(api))
            {
                _frameworkMessenger.Report("Requested Graphics API is not supported: " + api);
                return;
            }

            var backend = ChooseBackend(api,
                                        _userStartupProperties.AvoidVulkanWherePossible,
                                        NeoVeldridStartup.GetPlatformDefaultBackend(),
                                        GraphicsDevice.IsBackendSupported);

            if (GraphicsApiConverter.ConvertVeldridGraphicsBackendToApi(backend) == GraphicsApi)
            {
                _frameworkMessenger.Report("Requested Graphics API is already in use. Not changing");
                return;
            }

            RecreateDeviceAndReinitialiseAllResources(systemPreAppReinitialisation, backend);
        }

        public void RecreateDeviceAndReinitialiseAllResources(Action systemPreAppReinitialisation)
        {
            RecreateDeviceAndReinitialiseAllResources(systemPreAppReinitialisation, GraphicsApiConverter.ConvertApiToVeldridGraphicsBackend(GraphicsApi));
        }

        private void RecreateDeviceAndReinitialiseAllResources(Action systemPreAppReinitialisation, GraphicsBackend graphicsBackend)
        {
            CurrentlyReinitialisingDevices = true;

            RecreateWithWindowHandlersMoved(() => Window,
                                            () =>
                                            {
                                                ReleaseResources();
                                                _vsync = Device.RawVeldridDevice.SyncToVerticalBlank;
                                            },
                                            () => CreateGraphicsDevice(graphicsBackend));

            systemPreAppReinitialisation();

            CurrentlyReinitialisingDevices = false;

            _applicationMessenger.QueueMessage(FrameworkMessage.GraphicsDeviceRecreated);
        }

        internal static void RecreateWithWindowHandlersMoved(Func<IWindow> currentWindow, Action releaseResources, Action createGraphicsDevice)
        {
            //Handlers (Core, Display) were attached once at startup. Take them off before release closes the old window, so closing raises nothing (Core's Closed stops the loop)
            var old = currentWindow();

            var closed = old.Closed;
            var resized = old.Resized;
            var focusLost = old.FocusLost;
            var focusGained = old.FocusGained;
            var closing = old.Closing;

            old.Closed = null;
            old.Resized = null;
            old.FocusLost = null;
            old.FocusGained = null;
            old.Closing = null;

            releaseResources();
            createGraphicsDevice();

            var created = currentWindow();

            created.Closed = closed;
            created.Resized = resized;
            created.FocusLost = focusLost;
            created.FocusGained = focusGained;
            created.Closing = closing;
        }

        public void ReleaseResources()
        {
            _frameworkMessenger.Report("Releasing all NeoVeldrid Components...");

            if (Device.TryWaitForIdle(TimeSpan.FromMilliseconds(500)))
            {
                Factory.DisposeAll();
                Device.Dispose();
            }
            else
            {
                _frameworkMessenger.Report("Swapchain is still busy (swap in flight did not finish); skipping device wait and dispose");
            }

            Window.Close();
        }
    }
}