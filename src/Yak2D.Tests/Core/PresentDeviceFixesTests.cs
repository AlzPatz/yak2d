using System;
using NeoVeldrid;
using NSubstitute;
using Xunit;
using Yak2D.Core;
using Yak2D.Internal;
using Yak2D.Utility;

namespace Yak2D.Tests
{
    public class PresentDeviceFixesTests
    {
        private static readonly Func<GraphicsBackend, bool> AllButD3D = b => b != GraphicsBackend.Direct3D11;

        // P2 F7 (c): a device recreation runs from Update while the previous frame's present task may sit between
        // WaitForIdle and SwapBuffers (Graphics.cs:172-190). ReleaseResources then disposes the device under it.
        // Both entry points must wait for rendering to complete first, as ShutdownManager.cs:36 already does.
        [Fact]
        public void T09_Backend_SetGraphicsApi_WaitsForRenderingBeforeRecreating()
        {
            var components = Substitute.For<ISystemComponents>();
            var graphics = Substitute.For<IGraphics>();
            graphics.WaitForRenderingToComplete(Arg.Any<TimeSpan>()).Returns(true);
            var backend = new Backend(components, Substitute.For<IResourceReinitialiser>(), graphics);

            backend.SetGraphicsApi(GraphicsApi.OpenGL);

            Received.InOrder(() =>
            {
                graphics.WaitForRenderingToComplete(Arg.Any<TimeSpan>());
                components.SetGraphicsApi(GraphicsApi.OpenGL, Arg.Any<Action>());
            });
        }

        [Fact]
        public void T09_CoreMessenger_DeviceReset_WaitsForRenderingBeforeRecreating()
        {
            var components = Substitute.For<ISystemComponents>();
            var graphics = Substitute.For<IGraphics>();
            graphics.WaitForRenderingToComplete(Arg.Any<TimeSpan>()).Returns(true);
            var messenger = new CoreMessenger(Substitute.For<IFrameworkMessenger>(), components,
                                              Substitute.For<IResourceReinitialiser>(), graphics);

            messenger.QueueMessage(CoreMessage.DeviceOrRenderTargetsReset);
            messenger.ProcessMessageQueue(new LoopProperties());

            Received.InOrder(() =>
            {
                graphics.WaitForRenderingToComplete(Arg.Any<TimeSpan>());
                components.RecreateDeviceAndReinitialiseAllResources(Arg.Any<Action>());
            });
        }

        // P3 F11: Metal and SystemDefault fall into the converter's `default: return OpenGL`
        // (GraphicsApiConverter.cs:45), so IsGraphicsApiSupported(Metal) is true wherever OpenGL is.
        [Theory]
        [InlineData(GraphicsApi.Metal)]
        [InlineData(GraphicsApi.SystemDefault)]
        public void T09_Converter_ThrowsForApisWithNoBackend(GraphicsApi api)
        {
            Assert.Throws<Yak2DException>(() => GraphicsApiConverter.ConvertApiToVeldridGraphicsBackend(api));
        }

        [Theory]
        [InlineData(GraphicsApi.Vulkan, GraphicsBackend.Vulkan)]
        [InlineData(GraphicsApi.OpenGL, GraphicsBackend.OpenGL)]
        [InlineData(GraphicsApi.Direct3D11, GraphicsBackend.Direct3D11)]
        public void T09_Converter_MapsSupportedApis(GraphicsApi api, GraphicsBackend expected)
        {
            Assert.Equal(expected, GraphicsApiConverter.ConvertApiToVeldridGraphicsBackend(api));
        }

        [Theory]
        [InlineData(GraphicsApi.Metal)]
        [InlineData(GraphicsApi.SystemDefault)]
        public void T09_IsApiSupported_FalseForApisWithNoBackend(GraphicsApi api)
        {
            Assert.False(SystemComponents.IsApiSupported(api, _ => true));
        }

        [Fact]
        public void T09_IsApiSupported_FollowsTheBackendCheck()
        {
            Assert.True(SystemComponents.IsApiSupported(GraphicsApi.Vulkan, b => b == GraphicsBackend.Vulkan));
            Assert.False(SystemComponents.IsApiSupported(GraphicsApi.OpenGL, b => b == GraphicsBackend.Vulkan));
        }

        // P3 F11 + R4-26: one choice routine for startup and SetGraphicsApi. A preferred API with no backend
        // (Metal) is treated as SystemDefault, and SystemDefault honours AvoidVulkanWherePossible
        // (SystemComponents.cs:186-191 used the raw platform default).
        [Fact]
        public void T09_ChooseBackend_MetalPreference_FallsBackToTheSystemDefault()
        {
            Assert.Equal(GraphicsBackend.Vulkan,
                         SystemComponents.ChooseBackend(GraphicsApi.Metal, false, GraphicsBackend.Vulkan, AllButD3D));
        }

        [Fact]
        public void T09_ChooseBackend_SystemDefault_HonoursAvoidVulkan()
        {
            Assert.Equal(GraphicsBackend.OpenGL,
                         SystemComponents.ChooseBackend(GraphicsApi.SystemDefault, true, GraphicsBackend.Vulkan, AllButD3D));
        }

        [Fact]
        public void T09_ChooseBackend_ExplicitVulkan_IsKeptEvenWhenAvoidingVulkan()
        {
            Assert.Equal(GraphicsBackend.Vulkan,
                         SystemComponents.ChooseBackend(GraphicsApi.Vulkan, true, GraphicsBackend.Vulkan, AllButD3D));
        }

        [Fact]
        public void T09_ChooseBackend_OnlyVulkanAvailable_UsesVulkanEvenWhenAvoiding()
        {
            Assert.Equal(GraphicsBackend.Vulkan,
                         SystemComponents.ChooseBackend(GraphicsApi.SystemDefault, true, GraphicsBackend.Vulkan, b => b == GraphicsBackend.Vulkan));
        }
    }
}
