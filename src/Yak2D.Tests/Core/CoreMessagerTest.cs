using System;
using NSubstitute;
using Xunit;
using Yak2D.Core;
using Yak2D.Internal;

namespace Yak2D.Tests
{
    public class CoreMessagerTest
    {
        [Fact]
        public void CoreMessenger_QueueMessenger_EnsureMessageTrackingWorksOnSingleAdd()
        {
            var debug = Substitute.For<IFrameworkMessenger>();
            var init = Substitute.For<IResourceReinitialiser>();
            var components = Substitute.For<ISystemComponents>();
            var graphics = Substitute.For<IGraphics>();
            graphics.WaitForRenderingToComplete(Arg.Any<TimeSpan>()).Returns(true);

            ICoreMessenger messenger = new CoreMessenger(debug, components, init, graphics);

            Assert.False(messenger.AreThereMessagesInQueue());

            messenger.QueueMessage(CoreMessage.DeviceOrRenderTargetsReset);

            Assert.True(messenger.AreThereMessagesInQueue());
        }

        [Fact]
        public void CoreMessenger_QueueMessenger_ValidateQueueEmptyingAndProcessingTriggers()
        {
            var debug = Substitute.For<IFrameworkMessenger>();
            var init = Substitute.For<IResourceReinitialiser>();
            var components = Substitute.For<ISystemComponents>();
            var graphics = Substitute.For<IGraphics>();
            graphics.WaitForRenderingToComplete(Arg.Any<TimeSpan>()).Returns(true);

            ICoreMessenger messenger = new CoreMessenger(debug, components, init, graphics);

            Assert.False(messenger.AreThereMessagesInQueue());

            messenger.QueueMessage(CoreMessage.DeviceOrRenderTargetsReset);
            messenger.QueueMessage(CoreMessage.DeviceOrRenderTargetsReset);
            messenger.QueueMessage(CoreMessage.DeviceOrRenderTargetsReset);
            messenger.QueueMessage(CoreMessage.DeviceOrRenderTargetsReset);
            messenger.QueueMessage(CoreMessage.DeviceOrRenderTargetsReset);

            Assert.True(messenger.AreThereMessagesInQueue());

            messenger.ProcessMessageQueue(new LoopProperties());

            Assert.False(messenger.AreThereMessagesInQueue());
        }
    }
}