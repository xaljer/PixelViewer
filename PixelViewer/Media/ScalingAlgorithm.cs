namespace Carina.PixelViewer.Media
{
	/// <summary>
	/// Algorithm for scaling image on display.
	/// </summary>
	enum ScalingAlgorithm
	{
		/// <summary>Nearest-neighbor, keeps sharp pixels when zooming in.</summary>
		NearestNeighbor,
		/// <summary>Bicubic (Mitchell-Netravali).</summary>
		Bicubic,
	}
}
