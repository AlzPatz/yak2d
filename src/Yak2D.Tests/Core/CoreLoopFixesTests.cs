using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Numerics;
using System.Reflection;
using NeoVeldrid;
using NSubstitute;
using Xunit;
using Yak2D.Core;
using Yak2D.Internal;

namespace Yak2D.Tests
{
    public class CoreLoopFixesTests
    {
    public class ManualTimer : ITimer
    {
        public double Now;
        public double Step; //added on every read, so a loop sees time pass
        public double Seconds { get { var t = Now; Now += Step; return t; } }
        public void Reset() { }
        public void Start() { }
    }

        //R4-01 UpdatePeriodFixedAdaptive.cs:72 sets the under-utilised flag with '>' instead of '<'
        [Fact]
        public void R4_01_Adaptive_UnderutilisedFlag_IsSetWhenUpdatesUseLittleOfThePeriod()
        {
            var analytics = Substitute.For<IDebugAnalytics>();
            var adaptive = new UpdatePeriodFixedAdaptive(Substitute.For<IFrameworkMessenger>(), analytics);
            var timer = new ManualTimer();
            var props = new LoopProperties { Running = true, FixedUpdateTimeStepInSeconds = 0.01, SmallestFixedUpdateTimeStepInSeconds = 0.01 };

            adaptive.MarkStartOfAnalysisPeriod(timer);                    //period starts at 0
            adaptive.ProcessSingleUpdate(0.01, props, Substitute.For<IFramesPerSecondMonitor>(),
                                         _ => { timer.Now = 0.1; return true; }, timer); //update took 0.1s
            timer.Now = 1.0;                                               //period is 1s -> 10% spent updating
            adaptive.AnalysePeriod(timer, props);

            Assert.Equal(0.1, analytics.Updater_UpdateProcessingPercentage, 3);
            Assert.True(analytics.Updater_UnderutilisedFlag, "10% utilisation is under the 40% threshold but the flag reads false");
        }

        //R4-02 UpdatePeriodFixed.cs:50 compares the percentage (0..1) to the frame-count constant 256
        [Fact]
        public void R4_02_Fixed_OverutilisedFlag_IsSetAfterSustainedOverutilisation()
        {
            var analytics = Substitute.For<IDebugAnalytics>();
            var fixedPeriod = new UpdatePeriodFixed(Substitute.For<IFrameworkMessenger>(), analytics);
            var timer = new ManualTimer();
            var props = new LoopProperties { Running = true, FixedUpdateTimeStepInSeconds = 0.01 };

            for (var frame = 0; frame < 300; frame++)
            {
                var start = frame * 1.0;
                timer.Now = start;
                fixedPeriod.MarkStartOfAnalysisPeriod(timer);
                fixedPeriod.ProcessSingleUpdate(0.01, props, Substitute.For<IFramesPerSecondMonitor>(),
                                                _ => { timer.Now = start + 1.0; return true; }, timer); //whole period updating
                fixedPeriod.AnalysePeriod(timer, props);
            }

            Assert.True(analytics.Updater_OverutilisedFlag, "300 consecutive 100%-utilised frames never raise the flag");
        }

        //R4-03 Core.cs:164-167 + UpdatePeriodVariable: the 'fractional' catch-up update runs right after a full
        //variable update, so the application gets Update(dt = 0) every drawn frame and UPS is double-counted
        [Fact]
        public void R4_03_VariableTimestep_WithFractionalUpdates_NeverCallsUpdateWithZeroTime()
        {
            var dts = new List<float>();
            var app = Substitute.For<IApplication>();
            app.CreateResources(Arg.Any<IServices>()).Returns(true);
            app.Update(Arg.Any<IServices>(), Arg.Any<float>()).Returns(ci =>
            {
                dts.Add(ci.ArgAt<float>(1));
                return dts.Count < 40;
            });

            var props = Substitute.For<IStartupPropertiesCache>();
            var config = StartupConfig.Default(100, 100, "t", false);
            config.UpdatePeriodType = UpdatePeriod.Variable;            //ProcessFractionalUpdatesBeforeDraw stays true (the default)
            props.User.Returns(config);

            var timer = new ManualTimer { Step = 0.004 };
            var timerFactory = Substitute.For<ITimerFactory>();
            timerFactory.Create().Returns(timer);

            var graphics = Substitute.For<IGraphics>();
            graphics.RenderingComplete.Returns(true);
            var windowUpdater = Substitute.For<IVeldridWindowUpdater>();
            windowUpdater.UpdateAndReturnIfWindowStillExists().Returns(true);
            var components = Substitute.For<ISystemComponents>();
            components.Window.Returns(Substitute.For<IWindow>());

            var core = new Yak2D.Core.Core(app,
                Substitute.For<IApplicationMessenger>(), Substitute.For<ICoreMessenger>(), Substitute.For<IFrameworkMessenger>(),
                timerFactory, new UpdatePeriodFactory(Substitute.For<IFrameworkMessenger>(), Substitute.For<IDebugAnalytics>()),
                Substitute.For<IFramesPerSecondMonitor>(), components, windowUpdater, props,
                Substitute.For<ISdl2EventProcessor>(), Substitute.For<IInputMouseKeyboard>(), Substitute.For<IInputGameController>(),
                graphics, Substitute.For<IDrawing>(), Substitute.For<IRenderQueue>(), Substitute.For<IServices>(), Substitute.For<IShutdownManager>());

            core.Run();

            var zeros = dts.Count(dt => dt == 0.0f);
            Assert.True(zeros == 0, $"{zeros} of {dts.Count} Update calls had secondsSinceLastUpdate == 0: [{string.Join(", ", dts.Take(12).Select(d => d.ToString("0.000", CultureInfo.InvariantCulture)))} ...]");
        }

        // A3: StartupConfig.FpsCalculationUpdatePeriod (StartupConfig.cs:116, configuration.md:55)
        // is never read; FpsTracker always uses the internal 1 s default (FpsTracker.cs:18).
        [Fact]
        public void A3_Fps_HonoursStartupConfigCalculationPeriod()
        {
            var timer = Substitute.For<Yak2D.Core.ITimer>();
            var timers = Substitute.For<ITimerFactory>();
            timers.Create().Returns(timer);
            var props = Substitute.For<IStartupPropertiesCache>();
            props.User.Returns(new StartupConfig { FpsCalculationUpdatePeriod = 0.25f });
            props.Internal.Returns(new InternalStartUpProperties { DefaultFpsTrackerUpdatePeriodInSeconds = 1.0f });

            var monitor = new FramesPerSecondMonitor(timers, props);
            for (var n = 0; n < 15; n++) monitor.RegisterDrawFrame();
            timer.Seconds.Returns(0.5);
            monitor.Update();

            Assert.Equal(30.0f, monitor.DrawFps, 3);
        }
    }
}
