namespace Eden.Floor
{
	using Unity.Entities;
	using Unity.Mathematics;

	/// <summary>
	/// Absolute coordinates of a loaded tile, on its entity.
	/// </summary>
	internal struct FloorTileCoordinate : IComponentData
	{
		public int2 Value;
	}

	/// <summary>
	/// Tile whose corner is at the origin of the world, on the entity of the floor. Tiles have absolute coordinates, and
	/// this converts them from and to world positions. <see cref="FloorOriginShiftSystem"/> changes it to stay near the vehicle.
	/// </summary>
	internal struct FloorOrigin : IComponentData
	{
		public int2 Tile;

		public int2 GetTile(float2 position)
		{
			return Tile + (int2)math.floor(position / FloorTileBuildJob.TILE_SIZE);
		}

		public float3 GetPosition(int2 tile)
		{
			// Subtracted as integers: far tiles would lose precision as floats.
			float2 position = (float2)(tile - Tile) * FloorTileBuildJob.TILE_SIZE;
			return new float3(position.x, 0.0f, position.y);
		}
	}
}
