using System;
using System.IO;
using System.Numerics;
using System.Runtime.InteropServices;
using NeoVeldrid;
using StbImageSharp;
using Yak2D.Internal;

namespace Yak2D.Surface
{
    //Decodes image files with StbImageSharp (public domain / MIT) and uploads them as 8 bit RGBA textures,
    //building any mip map levels on the CPU with a simple 2x2 box filter (widened to a 3-wide/3-high block at
    //the last column/row of an odd-sized level, so no source pixels are dropped)
    public class ImageLoader : IImageLoader
    {
        private readonly ISystemComponents _systemComponents;
        private readonly IFloatTextureBuilder _floatTextureBuilder;

        public ImageLoader(ISystemComponents systemComponents, IFloatTextureBuilder floatTextureBuilder)
        {
            _systemComponents = systemComponents;
            _floatTextureBuilder = floatTextureBuilder;
        }

        public Texture GenerateVeldridTextureFromStream(Stream stream, bool mipMap)
        {
            var pixels = Decode(stream, out var width, out var height);

            return CreateTexture(MirrorOverXAxisIfGraphicsApiRequires(width, height, pixels), width, height, mipMap);
        }

        public TextureData GenerateTextureDataFromStream(Stream stream)
        {
            //Not mirrored: Pixels row 0 is the top of the image on every backend. Any GL mirroring happens when
            //the data is turned into a texture (ISurfaces.CreateRgbaFromData), so a round trip is mirrored once
            var image = Decode(stream, out var width, out var height);

            var pixels = new Vector4[width * height];

            for (var p = 0; p < pixels.Length; p++)
            {
                var b = image[p];
                pixels[p] = new Vector4(b.R, b.G, b.B, b.A) / 255.0f;
            }

            return new TextureData
            {
                Width = width,
                Height = height,
                Pixels = pixels
            };
        }

        public Texture GenerateSingleWhitePixel()
        {
            return CreateTexture(new RgbaByte[] { new RgbaByte(255, 255, 255, 255) }, 1, 1, false);
        }

        public Texture GenerateRgbaVeldridTextureFromPixelData(RgbaByte[] data, uint width, uint height, bool mipMap)
        {
            return CreateTexture(data, width, height, mipMap);
        }

        public Texture GenerateFloat32VeldridTextureFromPixelData(float[] data, uint width, uint height)
        {
            return _floatTextureBuilder.GenerateFloat32VeldridTextureFromPixelData(data, width, height);
        }

        private static RgbaByte[] Decode(Stream stream, out uint width, out uint height)
        {
            var image = ImageResult.FromStream(stream, ColorComponents.RedGreenBlueAlpha);

            width = (uint)image.Width;
            height = (uint)image.Height;

            return MemoryMarshal.Cast<byte, RgbaByte>(image.Data).ToArray();
        }

        private T[] MirrorOverXAxisIfGraphicsApiRequires<T>(uint width, uint height, T[] data)
        {
            return PixelRowMirror.MirrorOverXAxisIfGraphicsApiRequires(_systemComponents.Device.BackendType, width, height, data);
        }

        private Texture CreateTexture(RgbaByte[] pixels, uint width, uint height, bool mipMap)
        {
            if (pixels == null)
            {
                throw new Yak2DException("Internal Framework Exception: Generating Texture from Pixel Data given a null data array", new ArgumentNullException("pixels"));
            }

            if (pixels.Length != width * height)
            {
                throw new Yak2DException("Internal Framework Exception: Generating Texture from Pixel Data mismatch between data array size and texture dimensions");
            }

            var mipLevels = mipMap ? NumberOfMipLevels(width, height) : 1u;

            var texture = _systemComponents.Factory.CreateTexture(TextureDescription.Texture2D(
                width, height, mipLevels, 1, PixelFormat.R8_G8_B8_A8_UNorm, TextureUsage.Sampled));

            var level = pixels;
            var levelWidth = width;
            var levelHeight = height;

            for (var mip = 0u; mip < mipLevels; mip++)
            {
                if (mip > 0)
                {
                    level = HalveSize(level, levelWidth, levelHeight, out levelWidth, out levelHeight);
                }

                _systemComponents.Device.RawVeldridDevice.UpdateTexture(texture, level, 0, 0, 0, levelWidth, levelHeight, 1, mip, 0);
            }

            return texture;
        }

        private static uint NumberOfMipLevels(uint width, uint height)
        {
            var levels = 1u;
            var size = Math.Max(width, height);
            while (size > 1)
            {
                size /= 2;
                levels++;
            }
            return levels;
        }

        //Each new pixel is the rounded average of the distinct source pixels it covers: a 2x2 block, except that
        //for an odd source width/height the last column/row of the output covers 3 source columns/rows (so up
        //to a 3x3 block in the corner) so the source's last column/row still reaches the next level.
        //Blocks are clamped to the source bounds. Output size stays max(1, w/2) x max(1, h/2)
        private static RgbaByte[] HalveSize(RgbaByte[] source, uint width, uint height, out uint newWidth, out uint newHeight)
        {
            newWidth = Math.Max(1u, width / 2);
            newHeight = Math.Max(1u, height / 2);

            var result = new RgbaByte[newWidth * newHeight];

            var oddWidth = width % 2 == 1;
            var oddHeight = height % 2 == 1;

            for (var y = 0u; y < newHeight; y++)
            {
                var yStart = Math.Min(y * 2, height - 1);
                var yEnd = Math.Min(y == newHeight - 1 && oddHeight ? y * 2 + 2 : y * 2 + 1, height - 1);

                for (var x = 0u; x < newWidth; x++)
                {
                    var xStart = Math.Min(x * 2, width - 1);
                    var xEnd = Math.Min(x == newWidth - 1 && oddWidth ? x * 2 + 2 : x * 2 + 1, width - 1);

                    uint r = 0, g = 0, b = 0, a = 0, n = 0;
                    for (var sy = yStart; sy <= yEnd; sy++)
                    {
                        for (var sx = xStart; sx <= xEnd; sx++)
                        {
                            var p = source[sy * width + sx];
                            r += p.R;
                            g += p.G;
                            b += p.B;
                            a += p.A;
                            n++;
                        }
                    }

                    var half = n / 2;
                    result[y * newWidth + x] = new RgbaByte(
                        (byte)((r + half) / n),
                        (byte)((g + half) / n),
                        (byte)((b + half) / n),
                        (byte)((a + half) / n));
                }
            }

            return result;
        }
    }
}
