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

namespace Yak2D.Tests
{
    public class FontLoadingFixesTests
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

        //R4-07 SubFontGenerator.cs:55 keeps BMFont's negative size (written when "match char height" is ticked),
        //so SubFontAtSize ordering and MeasureStringLength's fontSize / fnt.Size scale go negative
        [Fact]
        public void R4_07_NegativeBmFontSize_IsTreatedAsItsMagnitude()
        {
            var sub = Generator().Generate(Desc(Fnt("-32")));
            Assert.NotNull(sub);
            Assert.Equal(32.0f, sub.Size);

            var length = Manager().MeasureStringLength("AA", 32.0f, new FontModel(new List<SubFont> { sub }));
            Assert.Equal(24.0f, length);
        }

        //R4-08 SubFontTools.cs:110 parses floats with the current culture: in de-DE "10.5" reads as 105
        [Fact]
        public void R4_08_FloatFieldParsing_IsCultureInvariant()
        {
            var old = CultureInfo.CurrentCulture;
            try
            {
                CultureInfo.CurrentCulture = new CultureInfo("de-DE");
                var value = new SubFontTools(Substitute.For<IFrameworkMessenger>()).ExtractNamedFloatFromLine("size", "info face=\"x\" size=10.5 bold=0");
                Assert.Equal(10.5f, value);
            }
            finally
            {
                CultureInfo.CurrentCulture = old;
            }
        }

        //R4-09 SubFontGenerator.cs:88 Dictionary.Add throws on a repeated char id instead of the
        //"continuing without" path every other malformed line takes
        [Fact]
        public void R4_09_DuplicateCharId_DoesNotThrow()
        {
            var lines = Fnt("32", "char id=65   x=20 y=0 width=10 height=20 xoffset=0 yoffset=0 xadvance=12 page=0 chnl=15");
            var ex = Record.Exception(() => Generator().Generate(Desc(lines)));
            Assert.Null(ex);
        }

        //R4-10 FontLoader.cs:142-145 drops failed page textures from the list, so the survivors shift down and
        //FontCharacter.Page indexes the wrong page (or past the end, which Drawing.cs:519 indexes without a check)
        [Fact]
        public void R4_10_OneFailedPageTexture_DoesNotShiftOrDropPages()
        {
            var surfaces = Substitute.For<IGpuSurfaceManager>();
            var page1 = Substitute.For<ITexture>();
            surfaces.CreateFontTextureFromEmbeddedResource(Arg.Any<bool>(), Arg.Is<string>(s => s.EndsWith("_0")), Arg.Any<ImageFormat>(), Arg.Any<SamplerType>()).Returns((ITexture)null);
            surfaces.CreateFontTextureFromEmbeddedResource(Arg.Any<bool>(), Arg.Is<string>(s => s.EndsWith("_1")), Arg.Any<ImageFormat>(), Arg.Any<SamplerType>()).Returns(page1);
            var props = Substitute.For<IStartupPropertiesCache>();
            props.User.Returns(new StartupConfig());
            var loader = new FontLoader(Substitute.For<IApplicationAssembly>(), Substitute.For<IFontsAssembly>(), Substitute.For<IFrameworkMessenger>(),
                                        surfaces, props, Generator(), Substitute.For<IFileSystem>());

            var lines = new List<string>
            {
                "info face=\"x\" size=32",
                "common lineHeight=38 base=30 scaleW=256 scaleH=256 pages=2",
                "page id=0 file=\"x_0.png\"",
                "page id=1 file=\"x_1.png\"",
                "chars count=2",
                "char id=65 x=0 y=0 width=10 height=20 xoffset=0 yoffset=0 xadvance=12 page=0 chnl=15",
                "char id=66 x=0 y=0 width=10 height=20 xoffset=0 yoffset=0 xadvance=12 page=1 chnl=15",
            };

            var desc = loader.TryToLoadSubFontDescription("Fonts", false, AssetSourceEnum.Embedded, ImageFormat.PNG, lines);
            var sub = desc == null ? null : Generator().Generate(desc);

            //Acceptable outcomes: the sub font is rejected, or every char's page indexes its own page's texture
            Assert.True(sub == null || (sub.Textures.Length == 2 && sub.Textures[1] == page1),
                        $"sub font built with {sub?.Textures.Length} texture(s); char 'B' (page 1) would index past the end, 'A' (page 0) draws from page 1's texture");
        }

        //R4-11 FontManager.cs:87-88 turns every '.' in the File path into '/', so a FontFolder with a dot
        //anywhere ("./Fonts", "../assets/Fonts", or any absolute path under ~/.local) never matches a file
        [Fact]
        public void R4_11_FileFonts_LoadFromAFontFolderWhosePathContainsADot()
        {
            var root = Path.Combine(AppContext.BaseDirectory, "review4.fonts", "My.Fonts");
            Directory.CreateDirectory(root);
            File.WriteAllLines(Path.Combine(root, "arial_22.fnt"), new[] { "info size=22" });
            var config = new StartupConfig { FontFolder = root };

            //What FontManager asks the loader for
            var captured = new List<string>();
            var mock = Substitute.For<IFontLoader>();
            mock.FindDotFntFileNamePartialMatchesFromEmbeddedResource(Arg.Any<bool>(), Arg.Any<string>()).Returns(new List<string> { "a" });
            mock.ReadStreamToStringList(Arg.Any<Stream>()).Returns(new List<string> { "line" });
            mock.TryToLoadSubFontDescription(Arg.Any<string>(), Arg.Any<bool>(), Arg.Any<AssetSourceEnum>(), Arg.Any<ImageFormat>(), Arg.Any<List<string>>()).Returns(new CandidateSubFontDesc());
            mock.GenerateFontFromDescriptionInfo(Arg.Any<CandidateFontDesc>()).Returns(new FontModel(new List<SubFont> { new SubFont(1, 1, null, null, false, null) }));
            mock.FindDotFntFileNamePartialMatchesFromFileResource(Arg.Do<string>(s => captured.Add(s))).Returns(new List<string>());
            var manager = Manager(mock, config);
            Record.Exception(() => manager.LoadUserFont("arial", AssetSourceEnum.File, ImageFormat.PNG));
            Assert.Single(captured);

            //What the real loader finds with that search string on the real file system
            var props = Substitute.For<IStartupPropertiesCache>();
            props.User.Returns(config);
            var real = new FontLoader(Substitute.For<IApplicationAssembly>(), Substitute.For<IFontsAssembly>(), Substitute.For<IFrameworkMessenger>(),
                                      Substitute.For<IGpuSurfaceManager>(), props, Generator(), new FileSystem());
            var matches = real.FindDotFntFileNamePartialMatchesFromFileResource(captured[0]);

            Assert.True(matches.Count == 1, $"search string '{captured[0]}' matched {matches.Count} files under '{root}'");
        }

        //R4-12 (simulated Windows) FontLoader.cs:55 matches with string.Contains against Directory.GetFiles output,
        //which uses '\' on Windows, but FontManager.cs:84 always builds the search with '/'
        [Fact]
        public void R4_12_FileFonts_MatchWindowsDirectorySeparators_Simulated()
        {
            var fs = Substitute.For<IFileSystem>();
            fs.GetFilesInDirectory("Fonts", Arg.Any<string>(), Arg.Any<SearchOption>()).Returns(new[] { @"Fonts\arial_22.fnt" });
            var props = Substitute.For<IStartupPropertiesCache>();
            props.User.Returns(new StartupConfig { FontFolder = "Fonts" });
            var loader = new FontLoader(Substitute.For<IApplicationAssembly>(), Substitute.For<IFontsAssembly>(), Substitute.For<IFrameworkMessenger>(),
                                        Substitute.For<IGpuSurfaceManager>(), props, Generator(), fs);

            //"Fonts/arial" is exactly what FontManager.LoadFont builds for LoadFont("arial", File) with the default FontFolder
            var matches = loader.FindDotFntFileNamePartialMatchesFromFileResource("Fonts/arial");
            Assert.Single(matches);
        }

        // R4-24: sub-font discovery uses Contains (FontLoader.cs:46, :55), so LoadFont("arial") also takes
        // arialbold_22.fnt and arial_22.fnt.bak and merges different faces into one FontModel. A match is the
        // search path followed by ".fnt" or by "_<suffix>.fnt" (the BMFont size-suffix convention).
        [Fact]
        public void T11a_EmbeddedDiscovery_MatchesOnlyThisFontsSizeFiles()
        {
            var app = Substitute.For<IApplicationAssembly>();
            app.Name.Returns("App");
            app.GetManifestResourceNames().Returns(new List<string>
            {
                "App.Fonts.arial_22.fnt", "App.Fonts.arial_32.fnt", "App.Fonts.arialbold_22.fnt",
                "App.Fonts.arial_22.fnt.bak", "App.Fonts.arial_22.png", "App.Other.Fonts.arial_22.fnt"
            });
            var loader = new FontLoader(app, Substitute.For<IFontsAssembly>(), Substitute.For<IFrameworkMessenger>(),
                                        Substitute.For<IGpuSurfaceManager>(), Substitute.For<IStartupPropertiesCache>(), Generator(),
                                        Substitute.For<IFileSystem>());

            var matches = loader.FindDotFntFileNamePartialMatchesFromEmbeddedResource(false, "Fonts.arial");

            Assert.Equal(new[] { "App.Fonts.arial_22.fnt", "App.Fonts.arial_32.fnt" }, matches.OrderBy(x => x).ToArray());
        }

        [Fact]
        public void T11a_FileDiscovery_MatchesOnlyThisFontsSizeFiles()
        {
            var fs = Substitute.For<IFileSystem>();
            fs.GetFilesInDirectory("Fonts", Arg.Any<string>(), Arg.Any<SearchOption>())
              .Returns(new[] { "Fonts/arial_22.fnt", "Fonts/arial.fnt", "Fonts/arialbold_22.fnt", "Fonts/arial_22.fnt.bak", "Fonts/sub/arial_22.fnt" });
            var props = Substitute.For<IStartupPropertiesCache>();
            props.User.Returns(new StartupConfig { FontFolder = "Fonts" });
            var loader = new FontLoader(Substitute.For<IApplicationAssembly>(), Substitute.For<IFontsAssembly>(), Substitute.For<IFrameworkMessenger>(),
                                        Substitute.For<IGpuSurfaceManager>(), props, Generator(), fs);

            var matches = loader.FindDotFntFileNamePartialMatchesFromFileResource("Fonts/arial");

            Assert.Equal(new[] { "Fonts/arial.fnt", "Fonts/arial_22.fnt" }, matches.OrderBy(x => x, StringComparer.Ordinal).ToArray());
        }

        // R4-15: FontModel.cs:66 assigns closestSmaller in the "closer larger" branch. Harmless while the
        // constructor sorts by size; this pins today's rule (the nearest size at or above the request, else the
        // largest below) so the fix can't change it. It passes before and after the fix.
        [Fact]
        public void T11a_SubFontAtSize_PicksTheNearestSizeAtOrAbove()
        {
            var subs = new List<SubFont>
            {
                Generator().Generate(Desc(Fnt("40"))),
                Generator().Generate(Desc(Fnt("10"))),
                Generator().Generate(Desc(Fnt("22")))
            };
            var model = new FontModel(subs);

            Assert.Equal(22.0f, model.SubFontAtSize(20.0f).Size);
            Assert.Equal(40.0f, model.SubFontAtSize(24.0f).Size);
            Assert.Equal(10.0f, model.SubFontAtSize(4.0f).Size);
            Assert.Equal(40.0f, model.SubFontAtSize(41.0f).Size);
        }
    }
}
