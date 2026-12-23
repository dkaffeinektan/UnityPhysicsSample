namespace Eden.Floor
{
	using System;
	using Unity.Collections;
	using Unity.Entities;
	using Unity.Jobs;
	using Unity.Mathematics;
	using Unity.Physics;
	using UnityEngine;
	using UnityEngine.Rendering;
	using Collider = Unity.Physics.Collider;

	/// <summary>
	/// A tile being built in a job. It owns the results of the job until they are taken: Dispose frees the others, at any
	/// time, even while the job is running.
	/// </summary>
	internal sealed class FloorTileBuild : IDisposable
	{
		#region Fields
		private const MeshUpdateFlags NO_MESH_CHECKS = MeshUpdateFlags.DontRecalculateBounds
			| MeshUpdateFlags.DontValidateIndices
			| MeshUpdateFlags.DontNotifyMeshUsers;

		private static readonly VertexAttributeDescriptor[] VERTEX_ATTRIBUTES =
		{
			new VertexAttributeDescriptor(VertexAttribute.Position, VertexAttributeFormat.Float32, 3),
			new VertexAttributeDescriptor(VertexAttribute.Normal, VertexAttributeFormat.Float32, 3)
		};

		private readonly int2 _coordinate = int2.zero;
		private readonly Bounds _bounds = default;
		private JobHandle _job = default;
		private NativeReference<BlobAssetReference<Collider>> _collider = default;
		private Mesh.MeshDataArray _graphics = default;
		private bool _hasGraphics = false;
		#endregion Fields

		#region Properties
		public int2 Coordinate { get { return _coordinate; } }

		public bool IsFinished { get { return _job.IsCompleted; } }
		#endregion Properties

		#region Constructors
		public FloorTileBuild(in FloorNoise noise, int2 coordinate)
		{
			const float TILE_SIZE = FloorTileBuildJob.TILE_SIZE;
			const int GRAPHIC_POINTS = FloorTileBuildJob.GRAPHIC_POINTS;
			const int GRAPHIC_QUADS = FloorTileBuildJob.GRAPHIC_QUADS;

			_coordinate = coordinate;
			_bounds = new Bounds(
				new Vector3(TILE_SIZE * 0.5f, 0.0f, TILE_SIZE * 0.5f),
				new Vector3(TILE_SIZE, noise.Amplitude * 2.0f, TILE_SIZE));

			_collider = new NativeReference<BlobAssetReference<Collider>>(Allocator.Persistent);
			_graphics = Mesh.AllocateWritableMeshData(1);
			_hasGraphics = true;

			Mesh.MeshData meshData = _graphics[0];
			meshData.SetVertexBufferParams(GRAPHIC_POINTS * GRAPHIC_POINTS, VERTEX_ATTRIBUTES);
			meshData.SetIndexBufferParams(GRAPHIC_QUADS * GRAPHIC_QUADS * FloorTileBuildJob.INDICES_PER_QUAD, IndexFormat.UInt16);

			FloorTileBuildJob job = new FloorTileBuildJob
			{
				Noise = noise,
				Coordinate = coordinate,
				Collider = _collider,
				Graphics = meshData
			};
			_job = job.Schedule();
		}
		#endregion Constructors

		#region Methods
		#region Public Methods
		/// <summary>
		/// Waits for the job if needed. The caller becomes the owner of the collider.
		/// </summary>
		public BlobAssetReference<Collider> TakeCollider()
		{
			_job.Complete();
			BlobAssetReference<Collider> collider = _collider.Value;
			_collider.Value = default;
			return collider;
		}

		/// <summary>
		/// Waits for the job if needed. The caller becomes the owner of the mesh.
		/// </summary>
		public Mesh TakeMesh()
		{
			_job.Complete();

			Mesh.MeshData meshData = _graphics[0];
			int indexCount = meshData.GetIndexData<ushort>().Length;
			meshData.subMeshCount = 1;
			meshData.SetSubMesh(0, new SubMeshDescriptor(0, indexCount), NO_MESH_CHECKS);

			Mesh mesh = new Mesh();
			mesh.name = $"FloorTile ({_coordinate.x}, {_coordinate.y})";
			_hasGraphics = false;
			Mesh.ApplyAndDisposeWritableMeshData(_graphics, mesh, NO_MESH_CHECKS);
			mesh.bounds = _bounds;
			return mesh;
		}

		public void Dispose()
		{
			_job.Complete();

			if (_collider.IsCreated)
			{
				if (_collider.Value.IsCreated)
				{
					_collider.Value.Dispose();
				}

				_collider.Dispose();
			}

			if (_hasGraphics)
			{
				_graphics.Dispose();
				_hasGraphics = false;
			}
		}
		#endregion Public Methods
		#endregion Methods
	}
}
