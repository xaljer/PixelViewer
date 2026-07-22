using Avalonia.Media.Imaging;

namespace Carina.PixelViewer.Media
{
	static class ImageInterpolationModeExtensions
	{
		/// <summary>
		/// Convert to <see cref="BitmapInterpolationMode"/>.
		/// </summary>
		public static BitmapInterpolationMode ToAvalonia(this ScalingAlgorithm algorithm) => algorithm switch
		{
			ScalingAlgorithm.NearestNeighbor => BitmapInterpolationMode.None,
			_ => BitmapInterpolationMode.HighQuality,
		};
	}
}
