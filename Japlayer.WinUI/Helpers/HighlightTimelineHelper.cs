#nullable enable
using System;
using System.Collections.Generic;

namespace Japlayer.Helpers
{
    public readonly record struct HighlightLayoutResult(
        double[] TickXPositions,
        double[] BubbleLeftPositions);

    public static class HighlightTimelineHelper
    {
        public const double ThumbnailWidth = 96.0;
        public const double ThumbnailHeight = 54.0;
        public const double DefaultThumbRadius = 9.0;
        public const double DefaultBubbleSpacing = 6.0;

        public static HighlightLayoutResult ComputeLayout(
            IReadOnlyList<int> sortedHighlightTimestamps,
            double durationSeconds,
            double sliderLeft,
            double sliderActualWidth,
            double canvasWidth,
            double thumbnailWidth = ThumbnailWidth,
            double thumbRadius = DefaultThumbRadius,
            double spacing = DefaultBubbleSpacing)
        {
            var count = sortedHighlightTimestamps.Count;
            if (count == 0 || durationSeconds <= 0 || sliderActualWidth <= 0 || canvasWidth <= 0)
            {
                return new HighlightLayoutResult([], []);
            }

            var tickXPositions = new double[count];
            var sliderActiveWidth = Math.Max(0, sliderActualWidth - (2 * thumbRadius));
            for (var index = 0; index < count; index++)
            {
                var ratio = Math.Clamp(sortedHighlightTimestamps[index] / durationSeconds, 0.0, 1.0);
                tickXPositions[index] = sliderLeft + thumbRadius + (ratio * sliderActiveWidth);
            }

            var bubbleLeftPositions = new double[count];
            var maxRight = Math.Max(0, canvasWidth - thumbnailWidth);
            for (var index = 0; index < count; index++)
            {
                bubbleLeftPositions[index] = Math.Clamp(
                    tickXPositions[index] - (thumbnailWidth * 0.5),
                    0,
                    maxRight);
            }

            // Left-to-right pass to push overlapping bubbles right.
            for (var index = 1; index < count; index++)
            {
                var minLeft = bubbleLeftPositions[index - 1] + thumbnailWidth + spacing;
                if (bubbleLeftPositions[index] < minLeft)
                {
                    bubbleLeftPositions[index] = minLeft;
                }
            }

            // Right-to-left pass to keep bubbles inside the canvas bounds.
            if (bubbleLeftPositions[count - 1] > maxRight)
            {
                bubbleLeftPositions[count - 1] = maxRight;
                for (var index = count - 2; index >= 0; index--)
                {
                    var maxLeft = bubbleLeftPositions[index + 1] - thumbnailWidth - spacing;
                    if (bubbleLeftPositions[index] > maxLeft)
                    {
                        bubbleLeftPositions[index] = maxLeft;
                    }
                }
            }

            return new HighlightLayoutResult(tickXPositions, bubbleLeftPositions);
        }
    }
}
