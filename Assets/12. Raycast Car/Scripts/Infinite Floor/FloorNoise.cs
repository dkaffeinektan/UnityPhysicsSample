namespace Eden.Floor
{
	using Unity.Collections;
	using Unity.Mathematics;

	/// <summary>
	/// Height of the floor at one point, with its derivatives along x and z.
	/// </summary>
	internal struct FloorSample
	{
		public float Height;
		public float2 Slope;
	}

	/// <summary>
	/// Infinite Gaussian random field: a lattice of independent normal values, smoothed by a Gaussian kernel.
	/// The correlation between two points falls to 1/e when they are <see cref="CharacteristicDistance"/> apart.
	/// </summary>
	internal struct FloorNoise
	{
		#region Fields
		// The kernel is cut 5 standard deviations away, where its weight is 4e-6: the cut is not visible in the heights.
		private const int WINDOW_SIZE = 10;
		private const int WINDOW_CELLS_BEFORE = 4;

		// A kernel of this standard deviation, relative to the characteristic distance, gives the 1/e correlation.
		private const double CELL_SIZE_RATIO = 0.5d;

		// PI^(-1/4), for each axis: it gives the smoothed field a variance of 1.
		private const float KERNEL_NORMALIZATION = 0.7511255f;

		// Heights are nearly linear in the field up to one standard deviation, and tend to the amplitude beyond.
		private const float LIMITER_GAIN = 0.5f;

		// Random.CreateFromIndex refuses uint.MaxValue.
		private const uint RANDOM_INDEX_MASK = 0x7FFFFFFFu;

		public uint Seed;
		public float Amplitude;
		public float CharacteristicDistance;
		#endregion Fields

		#region Methods
		#region Public Methods
		/// <summary>
		/// Samples a square grid of points, row by row along x.
		/// A point gets the same bits whatever the grid it is sampled from, as only its global index is used.
		/// </summary>
		/// <param name="firstPoint">Global index of the first point: its position divided by the spacing.</param>
		/// <param name="pointsPerSide">Number of points along x and along z.</param>
		/// <param name="pointSpacing">Distance between two points, in meters.</param>
		/// <param name="samples">Result, of length pointsPerSide * pointsPerSide.</param>
		public void SampleGrid(int2 firstPoint, int pointsPerSide, float pointSpacing, NativeArray<FloorSample> samples)
		{
			KernelAxis axisX = CreateAxis(firstPoint.x, pointsPerSide, pointSpacing);
			KernelAxis axisZ = CreateAxis(firstPoint.y, pointsPerSide, pointSpacing);
			NativeArray<float2> rows = SmoothAlongX(in axisX, in axisZ, pointsPerSide);

			for (int z = 0; z < pointsPerSide; z++)
			{
				int firstRow = axisZ.WindowStarts[z] - axisZ.FirstCell;

				for (int x = 0; x < pointsPerSide; x++)
				{
					float field = 0.0f;
					float2 fieldSlope = float2.zero;

					for (int i = 0; i < WINDOW_SIZE; i++)
					{
						float2 row = rows[(firstRow + i) * pointsPerSide + x];
						float2 weight = axisZ.Weights[z * WINDOW_SIZE + i];
						field += row.x * weight.x;
						fieldSlope += new float2(row.y * weight.x, row.x * weight.y);
					}

					samples[z * pointsPerSide + x] = LimitToAmplitude(field, fieldSlope);
				}
			}
		}
		#endregion Public Methods

		#region Internal Methods
		private KernelAxis CreateAxis(int firstPoint, int pointCount, float pointSpacing)
		{
			// Doubles keep the position inside a cell accurate far from the origin.
			double cellSize = CharacteristicDistance * CELL_SIZE_RATIO;
			KernelAxis axis = new KernelAxis
			{
				WindowStarts = new NativeArray<int>(pointCount, Allocator.Temp),
				Weights = new NativeArray<float2>(pointCount * WINDOW_SIZE, Allocator.Temp)
			};

			for (int point = 0; point < pointCount; point++)
			{
				double position = ((double)firstPoint + point) * pointSpacing / cellSize;
				double cell = math.floor(position);
				float fraction = (float)(position - cell);
				axis.WindowStarts[point] = (int)cell - WINDOW_CELLS_BEFORE;

				for (int i = 0; i < WINDOW_SIZE; i++)
				{
					float distance = fraction + WINDOW_CELLS_BEFORE - i;
					float weight = KERNEL_NORMALIZATION * math.exp(-0.5f * distance * distance);
					float derivative = -distance * weight / (float)cellSize;
					axis.Weights[point * WINDOW_SIZE + i] = new float2(weight, derivative);
				}
			}

			axis.FirstCell = axis.WindowStarts[0];
			axis.CellCount = axis.WindowStarts[pointCount - 1] - axis.FirstCell + WINDOW_SIZE;
			return axis;
		}

		/// <summary>
		/// First half of the separable kernel: for each lattice row, the smoothed value and its x derivative at each point.
		/// </summary>
		private NativeArray<float2> SmoothAlongX(in KernelAxis axisX, in KernelAxis axisZ, int pointsPerSide)
		{
			NativeArray<float2> rows = new NativeArray<float2>(axisZ.CellCount * pointsPerSide, Allocator.Temp);
			NativeArray<float> cells = new NativeArray<float>(axisX.CellCount, Allocator.Temp);

			for (int row = 0; row < axisZ.CellCount; row++)
			{
				for (int i = 0; i < axisX.CellCount; i++)
				{
					cells[i] = GetNormalValue(new int2(axisX.FirstCell + i, axisZ.FirstCell + row));
				}

				for (int x = 0; x < pointsPerSide; x++)
				{
					int firstCell = axisX.WindowStarts[x] - axisX.FirstCell;
					float2 sum = float2.zero;

					for (int i = 0; i < WINDOW_SIZE; i++)
					{
						sum += cells[firstCell + i] * axisX.Weights[x * WINDOW_SIZE + i];
					}

					rows[row * pointsPerSide + x] = sum;
				}
			}

			return rows;
		}

		/// <summary>
		/// Normal distribution of mean 0 and variance 1, by the Box-Muller transform.
		/// </summary>
		private float GetNormalValue(int2 cell)
		{
			uint index = math.hash(new uint3(math.asuint(cell), Seed));
			Random random = Random.CreateFromIndex(index & RANDOM_INDEX_MASK);

			// NextFloat can return 0 but never 1, and the logarithm needs a value above 0.
			float radius = math.sqrt(-2.0f * math.log(1.0f - random.NextFloat()));
			return radius * math.cos(2.0f * math.PI * random.NextFloat());
		}

		private FloorSample LimitToAmplitude(float field, float2 fieldSlope)
		{
			// Clamping would leave creases and flat areas, hyperbolic tangent keeps the surface smooth.
			float limited = math.tanh(field * LIMITER_GAIN);
			return new FloorSample
			{
				Height = Amplitude * limited,
				Slope = Amplitude * LIMITER_GAIN * (1.0f - limited * limited) * fieldSlope
			};
		}
		#endregion Internal Methods
		#endregion Methods

		/// <summary>
		/// Kernel weights along one axis. For each point: the first lattice cell of its window, and the weight and
		/// derivative of each cell in the window.
		/// </summary>
		private struct KernelAxis
		{
			public int FirstCell;
			public int CellCount;
			public NativeArray<int> WindowStarts;
			public NativeArray<float2> Weights;
		}
	}
}
