using System;
using System.Linq;
using System.Numerics;
using System.Reflection;
using NSubstitute;
using Xunit;
using Yak2D.Graphics;
using Yak2D.Internal;

namespace Yak2D.Tests
{
    public class StageConfigFixesTests
    {
        private static RenderStageVisitor RealVisitor() =>
            new RenderStageVisitor(null, null, null, null, null, null, null, null, null, null, null, null, null, null);

        private static int CallCount(object substitute, string methodName) =>
            substitute.ReceivedCalls().Count(c => c.GetMethodInfo().Name == methodName);

        // G2: Stages.SetXConfig(ulong) caches the model for the id and then uses the visitor's cached slot
        // for X. If the id is a different stage type, the X slot still holds the last X stage configured,
        // so the config silently goes to that other stage instead of failing.
        [Fact]
        public void G2_SetBloomConfig_WithNonBloomStageId_DoesNotReconfigurePreviousBloomStage()
        {
            var manager = Substitute.For<IRenderStageManager>();
            var visitor = RealVisitor();

            var bloom = Substitute.For<IBloomStageModel>();
            bloom.When(x => x.CacheInstanceInVisitor(Arg.Any<IRenderStageVisitor>()))
                 .Do(ci => ci.Arg<IRenderStageVisitor>().CacheStageModel(bloom));
            var blur = Substitute.For<IBlurStageModel>();
            blur.When(x => x.CacheInstanceInVisitor(Arg.Any<IRenderStageVisitor>()))
                .Do(ci => ci.Arg<IRenderStageVisitor>().CacheStageModel(blur));

            manager.RetrieveStageModel(1UL).Returns(bloom);
            manager.RetrieveStageModel(2UL).Returns(blur);

            var stages = new Stages(manager, Substitute.For<IViewportManager>(), visitor);

            stages.SetBloomConfig(1UL, new BloomEffectConfiguration { BrightnessThreshold = 0.5f }, 0.0f);

            try
            {
                stages.SetBloomConfig(2UL, new BloomEffectConfiguration { BrightnessThreshold = 0.9f }, 0.0f);
            }
            catch (Yak2DException)
            {
                //Throwing for a wrong-type id is an acceptable fix
            }

            Assert.Equal(1, CallCount(bloom, nameof(IBloomStageModel.SetEffectTransition)));
        }

        // Shared rig: a Drawing / Stages over a real RenderStageVisitor and substitute stage models.
        private static RenderStageVisitor Visitor() =>
            new RenderStageVisitor(null, null, null, null, null, null, null, null, null, null, null, null, null, null);

        // A10: IStages.Set*Config(ulong ...) (IStages.cs:212 etc.) "Update Render Stage Configuration" of the
        // stage id given. Passing the id of a stage of a different type silently re-configures whichever
        // stage of the right type was cached in the shared visitor last (Stages.cs:135-167, every Set*).
        [Fact]
        public void A10_Stages_SetColourEffectsConfig_WithNonColourStageId_DoesNotTouchAnotherStage()
        {
            var manager = Substitute.For<IRenderStageManager>();
            var visitor = Visitor();
            var colour = Substitute.For<IColourEffectsStageModel>();
            colour.When(m => m.CacheInstanceInVisitor(Arg.Any<IRenderStageVisitor>()))
                  .Do(c => c.Arg<IRenderStageVisitor>().CacheStageModel(colour));
            manager.RetrieveStageModel(10UL).Returns(colour);
            var bloom = Substitute.For<IBloomStageModel>();
            bloom.When(m => m.CacheInstanceInVisitor(Arg.Any<IRenderStageVisitor>()))
                 .Do(c => c.Arg<IRenderStageVisitor>().CacheStageModel(bloom));
            manager.RetrieveStageModel(20UL).Returns(bloom);

            var stages = new Stages(manager, Substitute.For<IViewportManager>(), visitor);
            stages.SetColourEffectsConfig(10UL, new ColourEffectConfiguration { Opacity = 1.0f }, 0.0f);

            Record.Exception(() => stages.SetColourEffectsConfig(20UL, new ColourEffectConfiguration { Opacity = 0.0f }, 0.0f));

            var calls = colour.ReceivedCalls().Count(c => c.GetMethodInfo().Name == nameof(IColourEffectsStageModel.SetEffectTransition));
            Assert.Equal(1, calls);
        }

        private static T SelfCaching<T>(IRenderStageManager manager, ulong id, Action<IRenderStageVisitor, T> cache)
            where T : class, IRenderStageModel
        {
            var model = Substitute.For<T>();
            model.When(m => m.CacheInstanceInVisitor(Arg.Any<IRenderStageVisitor>()))
                 .Do(c => cache(c.Arg<IRenderStageVisitor>(), model));
            manager.RetrieveStageModel(id).Returns(model);
            return model;
        }

        // Stages.cs:135-145 with every Set*(ulong ...): an id of the wrong stage type must throw, not fall
        // through to whatever stage of the right type the visitor cached last (or silently do nothing).
        [Fact]
        public void T02_SetColourEffectsConfig_WithABloomStageId_Throws()
        {
            var manager = Substitute.For<IRenderStageManager>();
            SelfCaching<IBloomStageModel>(manager, 20UL, (v, m) => v.CacheStageModel(m));
            var stages = new Stages(manager, Substitute.For<IViewportManager>(), Visitor());

            Assert.Throws<Yak2DException>(() => stages.SetColourEffectsConfig(20UL, new ColourEffectConfiguration(), 0.0f));
        }

        [Fact]
        public void T02_SetMixStageProperties_WithADrawStageId_Throws()
        {
            var manager = Substitute.For<IRenderStageManager>();
            SelfCaching<IDrawStageModel>(manager, 21UL, (v, m) => v.CacheStageModel(m));
            var stages = new Stages(manager, Substitute.For<IViewportManager>(), Visitor());

            Assert.Throws<Yak2DException>(() => stages.SetMixStageProperties(21UL, Vector4.One, 0.0f, false));
        }

        // P3 F15: BlurEffectConfiguration.MixAmount / Blur1DEffectConfiguration.MixAmount are documented 0 to 1
        // but Stages.cs:205 and :227 clamp only the lower bound.
        [Fact]
        public void T02_SetBlurConfigs_ClampMixAmountToOne()
        {
            var manager = Substitute.For<IRenderStageManager>();
            var blur = SelfCaching<IBlurStageModel>(manager, 30UL, (v, m) => v.CacheStageModel(m));
            var blur1d = SelfCaching<IBlur1DStageModel>(manager, 31UL, (v, m) => v.CacheStageModel(m));
            var stages = new Stages(manager, Substitute.For<IViewportManager>(), Visitor());

            var seen2d = -1.0f;
            var seen1d = -1.0f;
            blur.When(m => m.SetEffectTransition(ref Arg.Any<BlurEffectConfiguration>(), ref Arg.Any<float>()))
                .Do(c => seen2d = ((BlurEffectConfiguration)c.Args()[0]).MixAmount);
            blur1d.When(m => m.SetEffectTransition(ref Arg.Any<Blur1DEffectConfiguration>(), ref Arg.Any<float>()))
                  .Do(c => seen1d = ((Blur1DEffectConfiguration)c.Args()[0]).MixAmount);

            stages.SetBlurConfig(30UL, new BlurEffectConfiguration { MixAmount = 3.0f }, 0.0f);
            stages.SetBlur1DConfig(31UL, new Blur1DEffectConfiguration { MixAmount = 3.0f }, 0.0f);

            Assert.Equal(1.0f, seen2d);
            Assert.Equal(1.0f, seen1d);
        }

        // P5-10: the style shader divides by NumX/YDivisions (StyleFragment.glsl:118-119), TexelScaler (:185-186)
        // and Scratch (:213). Zero values reach it unclamped through Stages.SetStyleEffects*Config.
        [Fact]
        public void T02_SetStyleConfigs_ClampDivisorsAwayFromZero()
        {
            var manager = Substitute.For<IRenderStageManager>();
            var style = SelfCaching<IStyleEffectsStageModel>(manager, 40UL, (v, m) => v.CacheStageModel(m));
            var stages = new Stages(manager, Substitute.For<IViewportManager>(), Visitor());

            PixellateConfiguration pix = default;
            StaticConfiguration stat = default;
            OldMovieConfiguration movie = default;
            StyleEffectGroupConfiguration group = default;
            style.When(m => m.SetPixellateTransition(ref Arg.Any<PixellateConfiguration>(), Arg.Any<float>()))
                 .Do(c => pix = (PixellateConfiguration)c.Args()[0]);
            style.When(m => m.SetStaticTransition(ref Arg.Any<StaticConfiguration>(), Arg.Any<float>()))
                 .Do(c => stat = (StaticConfiguration)c.Args()[0]);
            style.When(m => m.SetOldMovieTransition(ref Arg.Any<OldMovieConfiguration>(), Arg.Any<float>()))
                 .Do(c => movie = (OldMovieConfiguration)c.Args()[0]);
            style.When(m => m.SetEffectGroupTransition(ref Arg.Any<StyleEffectGroupConfiguration>(), Arg.Any<float>()))
                 .Do(c => group = (StyleEffectGroupConfiguration)c.Args()[0]);

            stages.SetStyleEffectsPixellateConfig(40UL, new PixellateConfiguration { NumXDivisions = 0, NumYDivisions = -2 }, 0.0f);
            stages.SetStyleEffectsStaticConfig(40UL, new StaticConfiguration { TexelScaler = 0.0f }, 0.0f);
            stages.SetStyleEffectsOldMovieConfig(40UL, new OldMovieConfiguration { Scratch = 0.0f }, 0.0f);
            stages.SetStyleEffectsGroupConfig(40UL, new StyleEffectGroupConfiguration
            {
                Pixellate = new PixellateConfiguration { NumXDivisions = 0, NumYDivisions = 0 },
                Static = new StaticConfiguration { TexelScaler = 0.0f },
                OldMovie = new OldMovieConfiguration { Scratch = 0.0f }
            }, 0.0f);

            Assert.True(pix.NumXDivisions >= 1 && pix.NumYDivisions >= 1, "pixellate divisions reach the shader as zero or less");
            Assert.True(stat.TexelScaler > 0.0f, "static TexelScaler reaches the shader as zero");
            Assert.True(movie.Scratch > 0.0f, "old movie Scratch reaches the shader as zero");
            Assert.True(group.Pixellate.NumXDivisions >= 1 && group.Static.TexelScaler > 0.0f && group.OldMovie.Scratch > 0.0f,
                        "the group config skips the clamps");
        }
    }
}
