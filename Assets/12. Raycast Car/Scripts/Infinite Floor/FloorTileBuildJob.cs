namespace Eden.Floor
{
	using System.Runtime.InteropServices;
	using Unity.Burst;
	using Unity.Collections;
	using Unity.Entities;
	using Unity.Jobs;
	using Unity.Mathematics;
	using Unity.Physics;
	using Mesh = UnityEngine.Mesh;

	/// <summary>
	/// Vertex of the graphic mesh of a tile. The layout matches <see cref="FloorTileBuild"/>'s vertex attributes.
	/// </summary>
	[StructLayout(LayoutKind.Sequential)]
	internal struct FloorVertex
	{
		public float3 Position;
		public float3 Normal;
	}

	/// <summary>
	/// Builds the collider and the graphic mesh of one tile. Positions are relative to the lowest corner of the tile.
	/// </summary>
	/// <remarks>
	/// Compiled before its first use: managed code could round differently from Burst, and leave a gap between two tiles.
	/// </remarks>
	[BurstCompile(CompileSynchronously = true)]
	internal struct FloorTileBuildJob : IJob
	{
		#region Fields
		public const float TILE_SIZE = 128.0f;
		public const int COLLIDER_POINTS = 257;
		public const int COLLIDER_QUADS = COLLIDER_POINTS - 1;
		public const float COLLIDER_SPACING = TILE_SIZE / COLLIDER_QUADS;

		// One collider point out of 2: the surface is smooth enough, and the vertices fit 16 bit indices.
		public const int GRAPHIC_STRIDE = 2;
		public const int GRAPHIC_QUADS = COLLIDER_QUADS / GRAPHIC_STRIDE;
		public const int GRAPHIC_POINTS = GRAPHIC_QUADS + 1;

		public const int TRIANGLES_PER_QUAD = 2;
		public const int INDICES_PER_QUAD = 6;

		// Colliders of the same negative group never collide: a reed pressed under a vehicle would get stuck below the ground.
		public const int REED_GROUP = -12800;

		public FloorNoise Noise;
		public int2 Coordinate;
		public NativeReference<BlobAssetReference<Collider>> Collider;
		public Mesh.MeshData Graphics;
		#endregion Fields

		#region Static Methods
		/// <summary>
		/// Splits a quad of the grid in two triangles facing up. The diagonal alternates like a checkerboard. The number
		/// of quads per tile is even, so the alternation goes on across the tiles.
		/// </summary>
		public static void GetQuadTriangles(int x, int z, int pointsPerSide, out int3 first, out int3 second)
		{
			int corner00 = z * pointsPerSide + x;
			int corner10 = corner00 + 1;
			int corner01 = corner00 + pointsPerSide;
			int corner11 = corner01 + 1;

			if (((x + z) & 1) == 0)
			{
				first = new int3(corner00, corner01, corner11);
				second = new int3(corner00, corner11, corner10);
			}
			else
			{
				first = new int3(corner00, corner01, corner10);
				second = new int3(corner10, corner01, corner11);
			}
		}
		#endregion Static Methods

		#region Methods
		#region Public Methods
		public void Execute()
		{
			NativeArray<FloorSample> samples = new NativeArray<FloorSample>(COLLIDER_POINTS * COLLIDER_POINTS, Allocator.Temp);
			Noise.SampleGrid(Coordinate * COLLIDER_QUADS, COLLIDER_POINTS, COLLIDER_SPACING, samples);

			WriteGraphics(samples);
			Collider.Value = CreateCollider(samples);
		}
		#endregion Public Methods

		#region Internal Methods
		private BlobAssetReference<Collider> CreateCollider(NativeArray<FloorSample> samples)
		{
			NativeArray<float3> vertices = new NativeArray<float3>(samples.Length, Allocator.Temp);

			for (int i = 0; i < samples.Length; i++)
			{
				int2 point = new int2(i % COLLIDER_POINTS, i / COLLIDER_POINTS);
				vertices[i] = new float3(point.x * COLLIDER_SPACING, samples[i].Height, point.y * COLLIDER_SPACING);
			}

			int triangleCount = COLLIDER_QUADS * COLLIDER_QUADS * TRIANGLES_PER_QUAD;
			NativeArray<int3> triangles = new NativeArray<int3>(triangleCount, Allocator.Temp);
			int index = 0;

			for (int z = 0; z < COLLIDER_QUADS; z++)
			{
				for (int x = 0; x < COLLIDER_QUADS; x++)
				{
					GetQuadTriangles(x, z, COLLIDER_POINTS, out int3 first, out int3 second);
					triangles[index++] = first;
					triangles[index++] = second;
				}
			}

			// The samples have no gameplay layers: the floor collides with everything, like their other floors.
			CollisionFilter filter = CollisionFilter.Default;
			filter.GroupIndex = REED_GROUP;
			return MeshCollider.Create(vertices, triangles, filter);
		}

		private void WriteGraphics(NativeArray<FloorSample> samples)
		{
			NativeArray<FloorVertex> vertices = Graphics.GetVertexData<FloorVertex>();
			NativeArray<ushort> indices = Graphics.GetIndexData<ushort>();

			for (int i = 0; i < vertices.Length; i++)
			{
				int2 point = new int2(i % GRAPHIC_POINTS, i / GRAPHIC_POINTS) * GRAPHIC_STRIDE;
				FloorSample sample = samples[point.y * COLLIDER_POINTS + point.x];
				vertices[i] = new FloorVertex
				{
					Position = new float3(point.x * COLLIDER_SPACING, sample.Height, point.y * COLLIDER_SPACING),
					Normal = math.normalize(new float3(-sample.Slope.x, 1.0f, -sample.Slope.y))
				};
			}

			int index = 0;

			for (int z = 0; z < GRAPHIC_QUADS; z++)
			{
				for (int x = 0; x < GRAPHIC_QUADS; x++)
				{
					GetQuadTriangles(x, z, GRAPHIC_POINTS, out int3 first, out int3 second);

					for (int i = 0; i < 3; i++)
					{
						indices[index + i] = (ushort)first[i];
						indices[index + 3 + i] = (ushort)second[i];
					}

					index += INDICES_PER_QUAD;
				}
			}
		}
		#endregion Internal Methods
		#endregion Methods
	}
}
