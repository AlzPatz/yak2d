using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using Yak2D.Internal;

namespace Yak2D.Font
{
    public class FontLoader : IFontLoader
    {
        private readonly IFrameworkMessenger _frameworkMessenger;
        private readonly IGpuSurfaceManager _gpuSurfaceManager;
        private readonly ISubFontGenerator _subFontGenerator;
        private readonly IFileSystem _fileSystem;
        private readonly IAssembly _applicationAssembly;
        private readonly IAssembly _fontsAssembly;

        private readonly StartupConfig _startUpProperties;

        private static readonly Regex _sizeSuffixRegex = new Regex(@"^[_-]?[0-9]+\.fnt$", RegexOptions.CultureInvariant);

        public FontLoader(  IApplicationAssembly applicationAssembly,
                            IFontsAssembly fontsAssembly, 
                            IFrameworkMessenger frameworkMessenger,
                            IGpuSurfaceManager gpuSurfaceManager,
                            IStartupPropertiesCache startUpPropertiesCache,
                            ISubFontGenerator subFontGenerator,
                            IFileSystem fileSystem)

        {
            _applicationAssembly = applicationAssembly;
            _fontsAssembly = fontsAssembly;
            _frameworkMessenger = frameworkMessenger;
            _gpuSurfaceManager = gpuSurfaceManager;
            _subFontGenerator = subFontGenerator;
            _fileSystem = fileSystem;

            _startUpProperties = startUpPropertiesCache.User;
        }

        public List<string> FindDotFntFileNamePartialMatchesFromEmbeddedResource(bool isFrameworkInternal, string providedAssetPathNameWithoutAssemblyOrExtension)
        {
            //Append correct assembly name
            var fullSearchPath = string.Concat(isFrameworkInternal ? _fontsAssembly.Name : _applicationAssembly.Name, ".", providedAssetPathNameWithoutAssemblyOrExtension);

            var resourceNames = isFrameworkInternal ? _fontsAssembly.GetManifestResourceNames() : _applicationAssembly.GetManifestResourceNames();

            //Find all .fnt files that start with full search path followed by an optional size suffix
            var matches = (resourceNames ?? Enumerable.Empty<string>()).Where(x => IsSubFontMatch(x, fullSearchPath)).ToList();

            return matches;
        }

        public List<string> FindDotFntFileNamePartialMatchesFromFileResource(string providedAssetPathNameWithoutAssemblyOrExtension)
        {
            var files = _fileSystem.GetFilesInDirectory(_startUpProperties.FontFolder, "*.*", SearchOption.AllDirectories) ?? new string[0];

            //Directory separators differ by OS ('\' on Windows), so compare with both sides normalised to '/'
            //but return the original paths so they can be opened as given by the file system
            var search = (providedAssetPathNameWithoutAssemblyOrExtension ?? string.Empty).Replace('\\', '/');

            var matches = files.Where(x => x != null && IsSubFontMatch(x.Replace('\\', '/'), search)).ToList();

            return matches;
        }

        //A sub font file is the search path followed by ".fnt", or by an optional '_' / '-' and digits then ".fnt"
        //(the BMFont size-suffix convention, e.g. "notosans_22.fnt"). Case-sensitive
        private static bool IsSubFontMatch(string candidate, string prefix)
        {
            if (candidate == null || prefix == null || !candidate.StartsWith(prefix, StringComparison.Ordinal))
            {
                return false;
            }

            var remainder = candidate.Substring(prefix.Length);

            return remainder == ".fnt" || _sizeSuffixRegex.IsMatch(remainder);
        }

        public Stream LoadEmbeddedStream(bool isFrameworkInternal, string resourcePathName)
        {
            var assembly = isFrameworkInternal ? _fontsAssembly : _applicationAssembly;

            //It is bad to assume, but I know these were previously found so no skipping check if exists
            var stream = assembly.GetManifestResourceStream(resourcePathName);

            return stream;
        }

        public Stream LoadFileStream(string resourcePathName)
        {
            //It is bad to assume, but I know these were previously found so no skipping check if exists
            FileStream stream = _fileSystem.OpenRead(resourcePathName);

            return stream;
        }

        public List<string> ReadStreamToStringList(Stream stream)
        {
            if (stream == null)
            {
                return new List<string>();
            }

            var reader = new StreamReader(stream);
            var lines = new List<string>();
            string line;
            while ((line = reader.ReadLine()) != null)
            {
                lines.Add(line);
            }

            stream?.Dispose();

            return lines;
        }

        public CandidateSubFontDesc TryToLoadSubFontDescription(string fontBaseFolderWithoutAssemblyDoesNotEndInDivisor,
                                                                bool isFrameworkInternal,
                                                                AssetSourceEnum assetType,
                                                                ImageFormat imageFormat,
                                                                List<string> fntFileLines)
        {
            var resourceFolder = fontBaseFolderWithoutAssemblyDoesNotEndInDivisor;

            var extractedTexturePathsWithoutBasePath = _subFontGenerator.ExtractPngFilePathsFromDotFntLines(fntFileLines);

            if (extractedTexturePathsWithoutBasePath.Count == 0)
            {
                return null; //Fail Message already displayed in earlier method
            }

            var texturePathsWithoutBasePathsWithoutFileExtension = extractedTexturePathsWithoutBasePath.Select(x =>
            {
                if (!x.EndsWith(".png"))
                {
                    _frameworkMessenger.Report("Warning -> expected texture path name does not end with .png");
                }

                return x.Remove(x.Length - 4, 4);
            }).ToList();

            var textures = new List<ITexture>();
            var anyPageTextureFailed = false;

            texturePathsWithoutBasePathsWithoutFileExtension.ForEach(texturePath =>
            {
                ITexture texture = null;
                var texturePathWithoutExtension = string.Concat(resourceFolder, assetType == AssetSourceEnum.Embedded ? "." : "/", texturePath);

                switch (assetType)
                {
                    case AssetSourceEnum.Embedded:
                        texture = _gpuSurfaceManager.CreateFontTextureFromEmbeddedResource(isFrameworkInternal,
                                                                                           texturePathWithoutExtension,
                                                                                           imageFormat,
                                                                                           SamplerType.Anisotropic);
                        break;
                    case AssetSourceEnum.File:
                        texture = _gpuSurfaceManager.CreateFontTextureFromFile(texturePathWithoutExtension, imageFormat, SamplerType.Anisotropic);
                        break;
                }
                if (texture != null)
                {
                    textures.Add(texture);
                }
                else
                {
                    anyPageTextureFailed = true;
                }
            });

            //A missing page would shift every later page down an index while each character keeps its original
            //page number, so a sub font with any failed page texture is rejected (and loaded pages released)
            if (anyPageTextureFailed)
            {
                _frameworkMessenger.Report(string.Concat("Texture loads for font failed, rejecting sub font: ",
                                    resourceFolder, ",",
                                    " loaded ", textures.Count, " of ", texturePathsWithoutBasePathsWithoutFileExtension.Count, " pages,",
                                    " Framework Internal?== ", isFrameworkInternal));

                textures.ForEach(texture => _gpuSurfaceManager.DestroySurface(texture.Id));

                return null;
            }

            //Warn (but do not reject) when the declared page count differs from the page files listed
            var commonLine = fntFileLines?.FirstOrDefault(line => line != null && line.StartsWith("common "));
            if (commonLine != null)
            {
                var declaredPages = new SubFontTools(_frameworkMessenger).ExtractNamedIntFromLine("pages", commonLine);
                if (declaredPages != null && declaredPages.Value != texturePathsWithoutBasePathsWithoutFileExtension.Count)
                {
                    _frameworkMessenger.Report(string.Concat("Warning -> font pages= value (", declaredPages.Value,
                                        ") differs from the number of page files (", texturePathsWithoutBasePathsWithoutFileExtension.Count, "): ",
                                        resourceFolder));
                }
            }

            return new CandidateSubFontDesc
            {
                DotFntLines = fntFileLines,
                TexturePaths = texturePathsWithoutBasePathsWithoutFileExtension,
                Textures = textures
            };
        }

        public FontModel GenerateFontFromDescriptionInfo(CandidateFontDesc fontDescription)
        {
            if (fontDescription == null)
            {
                _frameworkMessenger.Report("Null font description object passed to font loader");
                return null;
            }

            var subFontDescs = fontDescription.CandidateSubFonts;

            var subFonts = new List<SubFont>();

            subFontDescs.ForEach(desc =>
            {
                var subFont = _subFontGenerator.Generate(desc);
                if (subFont == null)
                {
                    _frameworkMessenger.Report(string.Concat("Failed to create subfont within: ", fontDescription.Name));
                }
                else
                {
                    subFonts.Add(subFont);
                }
            });

            return new FontModel(subFonts);
        }
    }
}