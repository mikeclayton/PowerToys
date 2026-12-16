// Copyright (c) Microsoft Corporation
// The Microsoft Corporation licenses this file to you under the MIT license.
// See the LICENSE file in the project root for more information.

using System;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.Threading;
using System.Threading.Tasks;

using MouseJump.Common.Capture;
using MouseJump.Models.Drawing;

namespace Microsoft.PowerToys.Settings.UI.Helpers
{
    /// <summary>
    /// Captures regions of a static image using high quality scaling, so the
    /// downscaled wallpaper in the Mouse Jump Settings preview doesn't look pixelated.
    /// </summary>
    internal sealed class SmoothImageCaptureProvider : IScreenshotCaptureProvider
    {
        private readonly Image _sourceImage;

        public SmoothImageCaptureProvider(Image sourceImage)
        {
            _sourceImage = sourceImage ?? throw new ArgumentNullException(nameof(sourceImage));
        }

        public Task<Bitmap> CaptureAsync(RectangleInfo sourceArea, SizeInfo thumbnailSize, CancellationToken cancellationToken = default)
        {
            cancellationToken.ThrowIfCancellationRequested();

            var target = thumbnailSize.Round().ToSize();
            var thumbnail = new Bitmap(target.Width, target.Height, PixelFormat.Format32bppPArgb);

            using var graphics = System.Drawing.Graphics.FromImage(thumbnail);
            graphics.InterpolationMode = InterpolationMode.HighQualityBicubic;
            graphics.PixelOffsetMode = PixelOffsetMode.Half;

            using var attributes = new ImageAttributes();
            attributes.SetWrapMode(WrapMode.TileFlipXY);

            var source = sourceArea.ToRectangle();
            graphics.DrawImage(
                _sourceImage,
                new Rectangle(0, 0, target.Width, target.Height),
                source.X,
                source.Y,
                source.Width,
                source.Height,
                GraphicsUnit.Pixel,
                attributes);

            return Task.FromResult(thumbnail);
        }
    }
}
