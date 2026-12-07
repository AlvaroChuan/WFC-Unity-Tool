namespace WFC.Core
{
    /// <summary>
    /// Face directions of a cell. The numeric values are the table indices used by every solver
    /// (CPU masks and GPU buffers), so they must not be reordered.
    /// Grid convention: index = x + z * X + y * X * Z.
    /// </summary>
    public enum Direction
    {
        Up = 0,     // Z+
        Down = 1,   // Z-
        Right = 2,  // X+
        Left = 3,   // X-
        Above = 4,  // Y+
        Below = 5,  // Y-
    }

    public static class Directions
    {
        public const int Count = 6;

        public static Direction Opposite(this Direction d)
        {
            switch (d)
            {
                case Direction.Up: return Direction.Down;
                case Direction.Down: return Direction.Up;
                case Direction.Right: return Direction.Left;
                case Direction.Left: return Direction.Right;
                case Direction.Above: return Direction.Below;
                default: return Direction.Above;
            }
        }

        public static bool IsHorizontal(this Direction d) => d <= Direction.Left;

        /// <summary>Cell offset (dx, dy, dz) of the neighbour in direction d.</summary>
        public static (int dx, int dy, int dz) Offset(this Direction d)
        {
            switch (d)
            {
                case Direction.Up: return (0, 0, 1);
                case Direction.Down: return (0, 0, -1);
                case Direction.Right: return (1, 0, 0);
                case Direction.Left: return (-1, 0, 0);
                case Direction.Above: return (0, 1, 0);
                default: return (0, -1, 0);
            }
        }
    }
}
