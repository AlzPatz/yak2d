using System;
using System.Collections.Generic;
using System.Numerics;
using System.Reflection;
using NeoVeldrid;
using NSubstitute;
using Silk.NET.SDL;
using Xunit;
using Yak2D.Core;
using Yak2D.Internal;

namespace Yak2D.Tests
{
    public class InputFixesTests
    {
        private static InputSnapshot Snapshot(float x, float y)
        {
            var snap = Substitute.For<InputSnapshot>();
            snap.KeyEvents.Returns(new List<KeyEvent>());
            snap.MouseEvents.Returns(new List<MouseEvent>());
            snap.MousePosition.Returns(new Vector2(x, y));
            return snap;
        }

        //R4-04 InputMouseKeyboard.cs:24/55/215: _isFirstFrame is readonly, set true and never cleared,
        //so MousePositionDeltaSinceLastFrame and MouseVelocity are always zero
        [Fact]
        public void R4_04_MouseDeltaAndVelocity_AreReportedAfterTheFirstFrame()
        {
            var components = Substitute.For<ISystemComponents>();
            var window = Substitute.For<IWindow>();
            window.Width.Returns(800u);
            window.Height.Returns(600u);
            components.Window.Returns(window);

            var input = new InputMouseKeyboard(Substitute.For<IFrameworkDebugOverlay>(), components);

            input.Update(Snapshot(10, 10), 0.1f);
            input.Update(Snapshot(30, 10), 0.1f);

            Assert.Equal(new Vector2(30, 10), input.MousePosition);
            Assert.Equal(new Vector2(20, 0), input.MousePositionDeltaSinceLastFrame);
            Assert.Equal(new Vector2(200, 0), input.MouseVelocity);
        }

        //R4-05 Input.cs:54 drops countIfUpThisFrame when forwarding to the game controller
        [Fact]
        public void R4_05_HowLongHasGamepadButtonBeenHeldDown_ForwardsCountIfUpThisFrame()
        {
            var pads = Substitute.For<IInputGameController>();
            var input = new Yak2D.Input.Input(Substitute.For<IFrameworkMessenger>(), pads,
                                              Substitute.For<IInputMouseKeyboard>(), Substitute.For<IVeldridWindowUpdater>());

            input.HowLongHasGamepadButtonBeenHeldDown(0, GamepadButton.A, true);

            pads.Received(1).HowLongHasGamepadButtonBeenHeldDown(0, GamepadButton.A, true);
        }

        //R4-06 Sdl2EventProcessor.cs:36-40 never forwards Controllerdeviceremoved, so InputGameController's
        //removal case (InputGameController.cs:165) is dead: unplugged pads stay "connected", GamepadRemoved never sent
        [Theory]
        [InlineData(EventType.Controllerdeviceadded)]
        [InlineData(EventType.Controllerdeviceremoved)]
        public void R4_06_ControllerHotplugEvents_AreForwardedToTheGameController(EventType type)
        {
            var pads = Substitute.For<IInputGameController>();
            var processor = new Sdl2EventProcessor(Substitute.For<ICoreMessenger>(), Substitute.For<IApplicationMessenger>(),
                                                   pads, Substitute.For<IInputMouseKeyboard>());
            try
            {
                var ev = new Event { Type = (uint)type };
                var method = typeof(Sdl2EventProcessor).GetMethod("ProcessEvent", BindingFlags.NonPublic | BindingFlags.Instance);
                method.Invoke(processor, new object[] { ev });

                pads.Received(1).CacheEvent(ref Arg.Any<Event>());
            }
            finally
            {
                processor.Shutdown();
            }
        }

        // R4-19: MouseVelocity = delta / timeSinceLastUpdateSeconds (InputMouseKeyboard.cs:223). Once R4-04 is
        // fixed, a zero-length update (R4-03 makes those common) gives Infinity or NaN.
        [Fact]
        public void T10_MouseVelocity_IsFiniteForAZeroLengthUpdate()
        {
            var components = Substitute.For<ISystemComponents>();
            var window = Substitute.For<IWindow>();
            window.Width.Returns(800u);
            window.Height.Returns(600u);
            components.Window.Returns(window);
            var input = new InputMouseKeyboard(Substitute.For<IFrameworkDebugOverlay>(), components);

            input.Update(Snapshot(10, 10), 0.1f);
            input.Update(Snapshot(30, 10), 0.1f);
            input.Update(Snapshot(40, 10), 0.0f);

            Assert.True(float.IsFinite(input.MouseVelocity.X) && float.IsFinite(input.MouseVelocity.Y),
                        $"velocity {input.MouseVelocity}");
            Assert.Equal(new Vector2(10, 0), input.MousePositionDeltaSinceLastFrame);
        }
    }
}
