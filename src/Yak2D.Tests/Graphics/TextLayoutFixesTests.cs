using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Numerics;
using System.Reflection;
using NSubstitute;
using Xunit;
using Yak2D.Core;
using Yak2D.Font;
using Yak2D.Internal;
using System.Runtime.CompilerServices;
using Yak2D.Graphics;

namespace Yak2D.Tests
{
    public class TextLayoutFixesTests
    {
        private static List<string> Fnt(string size, params string[] extra)
        {
            var lines = new List<string>
            {
                $"info face=\"x\" size={size} bold=0 italic=0",
                "common lineHeight=38 base=30 scaleW=256 scaleH=256 pages=1 packed=0",
                "page id=0 file=\"x_0.png\"",
                "chars count=2",
                "char id=63   x=0 y=0 width=10 height=20 xoffset=0 yoffset=0 xadvance=12 page=0 chnl=15",
                "char id=65   x=10 y=0 width=10 height=20 xoffset=0 yoffset=0 xadvance=12 page=0 chnl=15",
            };
            lines.AddRange(extra);
            return lines;
        }

        private static CandidateSubFontDesc Desc(List<string> lines, int textures = 1)
        {
            return new CandidateSubFontDesc
            {
                DotFntLines = lines,
                TexturePaths = Enumerable.Range(0, textures).Select(i => "x_" + i).ToList(),
                Textures = Enumerable.Range(0, textures).Select(_ => Substitute.For<ITexture>()).ToList()
            };
        }

        private static SubFontGenerator Generator() =>
            new SubFontGenerator(Substitute.For<IFrameworkMessenger>(), new SubFontTools(Substitute.For<IFrameworkMessenger>()));

        private static FontManager Manager(IFontLoader loader = null, StartupConfig config = null)
        {
            var id = Substitute.For<IIdGenerator>();
            var props = Substitute.For<IStartupPropertiesCache>();
            props.User.Returns(config ?? new StartupConfig { FontFolder = "Fonts" });
            var collection = Substitute.For<IFontCollection>();
            collection.Add(Arg.Any<ulong>(), Arg.Any<IFontModel>()).Returns(true);
            if (loader == null)
            {
                loader = Substitute.For<IFontLoader>();
                loader.FindDotFntFileNamePartialMatchesFromEmbeddedResource(Arg.Any<bool>(), Arg.Any<string>()).Returns(new List<string> { "a" });
                loader.ReadStreamToStringList(Arg.Any<Stream>()).Returns(new List<string> { "line" });
                loader.TryToLoadSubFontDescription(Arg.Any<string>(), Arg.Any<bool>(), Arg.Any<AssetSourceEnum>(), Arg.Any<ImageFormat>(), Arg.Any<List<string>>()).Returns(new CandidateSubFontDesc());
                loader.GenerateFontFromDescriptionInfo(Arg.Any<CandidateFontDesc>()).Returns(new FontModel(new List<SubFont> { new SubFont(1, 1, null, null, false, null) }));
            }
            return new FontManager(id, props, collection, loader);
        }

        //R4-13 FontManager.cs:224-241 skips characters the font lacks, but Drawing.cs:510-515 draws them as '?'
        //and advances by '?'.XAdvance, so Right/Centre justified text with such characters is offset
        [Fact]
        public void R4_13_MeasureStringLength_MatchesDrawForCharactersMissingFromTheFont()
        {
            var sub = Generator().Generate(Desc(Fnt("32")));
            var length = Manager().MeasureStringLength("AéA", 32.0f, new FontModel(new List<SubFont> { sub }));
            Assert.Equal(36.0f, length); //A + '?' + A, as DrawString lays it out
        }

        // A8: IDrawing/IFonts.MeasureStringLength "Measure pixel length (width) of a string"
        // (IFonts.cs:39, text.md:37) disagrees with what DrawString lays out: DrawString
        // (Drawing.cs:486-514) advances a tab by fontSize, applies kerning and draws missing
        // characters as '?', while FontManager.MeasureStringLength (FontManager.cs:224-240) skips all three.
        [Fact]
        public void A8_MeasureStringLength_MatchesDrawStringLayout()
        {
            var fm = (FontManager)RuntimeHelpers.GetUninitializedObject(typeof(FontManager));
            var chars = new Dictionary<char, FontCharacter>
            {
                ['A'] = new FontCharacter(256, 256, 0, 0, 10, 10, 0, 0, 10, 0),
                ['B'] = new FontCharacter(256, 256, 0, 0, 10, 10, 0, 0, 10, 0),
                ['?'] = new FontCharacter(256, 256, 0, 0, 10, 10, 0, 0, 8, 0),
            };
            var sub = new SubFont(10.0f, 12.0f, chars, new ITexture[0], false, new Dictionary<char, Dictionary<char, short>>());
            var font = Substitute.For<IFontModel>();
            font.SubFontAtSize(Arg.Any<float>()).Returns(sub);

            // DrawString: tab advances by fontSize (10)
            Assert.Equal(30.0f, fm.MeasureStringLength("A\tB", 10.0f, font));
            // DrawString: a missing character is drawn as '?' (advance 8)
            Assert.Equal(18.0f, fm.MeasureStringLength("Aé", 10.0f, font));
        }

        private static SubFont KernedFont()
        {
            var sub = Generator().Generate(Desc(Fnt("32",
                "char id=86   x=20 y=0 width=10 height=20 xoffset=0 yoffset=0 xadvance=12 page=0 chnl=15",
                "kernings count=1",
                "kerning first=65 second=86 amount=-2")));
            sub.Textures[0].Id.Returns(9UL);
            return sub;
        }

        private static (Drawing drawing, IDrawStageModel model) DrawingWithSystemFont(SubFont sub)
        {
            var manager = Substitute.For<IRenderStageManager>();
            var model = Substitute.For<IDrawStageModel>();
            model.When(x => x.CacheInstanceInVisitor(Arg.Any<IRenderStageVisitor>()))
                 .Do(ci => ci.Arg<IRenderStageVisitor>().CacheStageModel(model));
            manager.RetrieveStageModel(1UL).Returns(model);
            var fonts = Substitute.For<IFontManager>();
            fonts.SystemFont.Returns(new FontModel(new List<SubFont> { sub }));
            var visitor = new RenderStageVisitor(null, null, null, null, null, null, null, null, null, null, null, null, null, null);
            return (new Drawing(Substitute.For<IFrameworkMessenger>(), manager, visitor, fonts, Substitute.For<IGpuSurfaceManager>()), model);
        }

        private static List<float> GlyphLeftEdges(IDrawStageModel model) =>
            model.ReceivedCalls()
                 .Where(c => c.GetMethodInfo().Name == nameof(IDrawStageModel.DrawToDynamicQueue))
                 .Select(c => ((Vertex2D[])c.GetArguments()[3])[0].Position.X)
                 .ToList();

        // P4 note: kerning moves only the glyph, not the pen (Drawing.cs:523 x0 uses the adjust, :556 advances
        // without it). BMFont's amount shifts every following character. "AVA" with A->V -2: the second A must
        // start at 12 + 12 - 2 = 22, not 24.
        [Fact]
        public void T11b_DrawString_KerningMovesThePen()
        {
            var (drawing, model) = DrawingWithSystemFont(KernedFont());

            drawing.DrawString(1UL, CoordinateSpace.Screen, "AVA", Colour.White, 32.0f, Vector2.Zero, TextJustify.Left, 0.5f, 0);

            var edges = GlyphLeftEdges(model);
            Assert.Equal(3, edges.Count);
            Assert.Equal(0.0f, edges[0]);
            Assert.Equal(10.0f, edges[1]);
            Assert.Equal(22.0f, edges[2]);
        }

        [Fact]
        public void T11b_DrawString_KerningOff_UsesPlainAdvances()
        {
            var (drawing, model) = DrawingWithSystemFont(KernedFont());

            drawing.DrawString(1UL, CoordinateSpace.Screen, "AVA", Colour.White, 32.0f, Vector2.Zero, TextJustify.Left, 0.5f, 0, false);

            Assert.Equal(new[] { 0.0f, 12.0f, 24.0f }, GlyphLeftEdges(model).ToArray());
        }

        // Measure must follow the same rule (kerning on by default, as DrawString), or right/centre justify drifts.
        [Fact]
        public void T11b_MeasureStringLength_IncludesKerning()
        {
            var length = Manager().MeasureStringLength("AVA", 32.0f, new FontModel(new List<SubFont> { KernedFont() }));

            Assert.Equal(34.0f, length);
        }

        // Drawing.cs:514 falls back to fnt.Characters['?'], which throws KeyNotFoundException for a font without '?'.
        [Fact]
        public void T11b_DrawString_FontWithoutQuestionMark_SkipsMissingCharacters()
        {
            var lines = new List<string>
            {
                "info face=\"x\" size=32 bold=0 italic=0",
                "common lineHeight=38 base=30 scaleW=256 scaleH=256 pages=1 packed=0",
                "page id=0 file=\"x_0.png\"",
                "chars count=1",
                "char id=65   x=10 y=0 width=10 height=20 xoffset=0 yoffset=0 xadvance=12 page=0 chnl=15",
            };
            var sub = Generator().Generate(Desc(lines));
            sub.Textures[0].Id.Returns(9UL);
            var (drawing, model) = DrawingWithSystemFont(sub);

            var ex = Record.Exception(() =>
                drawing.DrawString(1UL, CoordinateSpace.Screen, "AéA", Colour.White, 32.0f, Vector2.Zero, TextJustify.Left, 0.5f, 0));

            Assert.Null(ex);
            Assert.Equal(new[] { 0.0f, 12.0f }, GlyphLeftEdges(model).ToArray());
            Assert.Equal(24.0f, Manager().MeasureStringLength("AéA", 32.0f, new FontModel(new List<SubFont> { sub })));
        }
    }
}
