using System;
using System.Collections.Generic;
using UnityEngine;

namespace Blocks.Gameplay.Core
{
    /// <summary>
    /// A map's rails, for the mine carts (2026-12-28): read straight from the track tiles in the exported map, so rails
    /// laid in Total Editor just work - nothing to place by hand in Unity.
    ///
    /// A track tile is any top face (flat or on a ramp) textured with tracks_*_straight / _turn / _end / _t_intersection
    /// (tracks_straight, tracks_wood_turn...). Which way it runs comes from how the picture lies on it. In the pictures:
    /// a straight runs up and down, an end's rails leave at the bottom, a turn joins the bottom and the right, and a T joins
    /// the left, the right and the bottom. Two tiles are joined when each has rails running to the other and they meet at the
    /// same height.
    ///
    /// Headings are 0 = +z, 1 = +x, 2 = -z, 3 = -x: +1 is a right turn, +3 a left turn. Positions are in the map's own space.
    /// </summary>
    public sealed class MineCartTracks
    {
        /// <summary>A block (meters).</summary>
        public const float CellSize = 2f;

        /// <summary>What the rider holds going into a junction.</summary>
        public enum Choice : byte
        {
            Unknown = 0,
            /// <summary>Nothing held: straight on, else right, else left.</summary>
            None = 1,
            Right = 2,
            Left = 3
        }

        public sealed class Cell
        {
            /// <summary>The middle of the tile's top face.</summary>
            public Vector3 Centre;
            /// <summary>How much it rises per meter towards +x and +z.</summary>
            public float SlopeX, SlopeZ;
            public string Kind;
            /// <summary>Which picture directions are +x/+z/... (headings of the picture's top and right).</summary>
            internal int Up, Right;
            internal int Open; // bit per heading with rails running that way
            /// <summary>The joined tile per heading, or -1.</summary>
            public readonly int[] Next = { -1, -1, -1, -1 };

            public int LinkCount => (Next[0] >= 0 ? 1 : 0) + (Next[1] >= 0 ? 1 : 0) + (Next[2] >= 0 ? 1 : 0) + (Next[3] >= 0 ? 1 : 0);

            /// <summary>The middle of the tile's edge towards <paramref name="heading"/>.</summary>
            public Vector3 Edge(int heading)
            {
                Vector3 d = Direction(heading) * (CellSize * 0.5f);
                return new Vector3(Centre.x + d.x, Centre.y + SlopeX * d.x + SlopeZ * d.z, Centre.z + d.z);
            }
        }

        private readonly List<Cell> m_Cells = new List<Cell>();
        private readonly Dictionary<long, List<int>> m_ByColumn = new Dictionary<long, List<int>>();
        private readonly List<int> m_Ends = new List<int>();

        public IReadOnlyList<Cell> Cells => m_Cells;

        /// <summary>Tiles where the rails stop (joined on one side only), in an order that's the same on every machine.</summary>
        public IReadOnlyList<int> Ends => m_Ends;

        public static Vector3 Direction(int heading)
        {
            switch (heading & 3)
            {
                case 0: return new Vector3(0f, 0f, 1f);
                case 1: return new Vector3(1f, 0f, 0f);
                case 2: return new Vector3(0f, 0f, -1f);
                default: return new Vector3(-1f, 0f, 0f);
            }
        }

        // =====================================================================================
        // Reading the map
        // =====================================================================================

        /// <summary>"straight", "turn", "end" or "t_intersection" for a track tile's texture / material name, otherwise null.</summary>
        public static string KindOf(string textureName)
        {
            if (string.IsNullOrEmpty(textureName)) return null;
            string name = textureName.Replace(" (Instance)", "");
            int slash = name.LastIndexOfAny(new[] { '/', '\\' });
            if (slash >= 0) name = name.Substring(slash + 1);
            int dot = name.LastIndexOf('.');
            if (dot > 0) name = name.Substring(0, dot);
            if (!name.StartsWith("tracks_", StringComparison.OrdinalIgnoreCase)) return null;
            foreach (string kind in new[] { "straight", "turn", "end", "t_intersection" })
            {
                if (name.EndsWith("_" + kind, StringComparison.OrdinalIgnoreCase)) return kind;
            }
            return null;
        }

        /// <summary>
        /// Adds the track tiles among these triangles (corners already in the map's space). Runs of straight track are joined
        /// into long rectangles by the exporter, so every tile whose middle a triangle covers counts.
        /// </summary>
        public void AddTriangles(string kind, IReadOnlyList<Vector3> corners, IReadOnlyList<Vector3> normals, IReadOnlyList<Vector2> uvs, IReadOnlyList<int> triangles)
        {
            for (int t = 0; t + 2 < triangles.Count; t += 3)
            {
                int i0 = triangles[t], i1 = triangles[t + 1], i2 = triangles[t + 2];
                Vector3 a = corners[i0], b = corners[i1], c = corners[i2];
                Vector3 normal = normals.Count == corners.Count
                    ? normals[i0] + normals[i1] + normals[i2]
                    : Vector3.Cross(b - a, c - a); // not imported: the way round its corners go
                if (normal.y < 0.3f * normal.magnitude) continue; // only tops

                float det = (b.x - a.x) * (c.z - a.z) - (c.x - a.x) * (b.z - a.z);
                if (Mathf.Abs(det) < 1e-4f) continue;

                // Height and picture position change evenly across the triangle: work out how fast, per meter of x and z.
                Vector2 rise = Gradient(a, b, c, det, a.y, b.y, c.y);
                Vector2 up = Gradient(a, b, c, det, uvs[i0].y, uvs[i1].y, uvs[i2].y);
                Vector2 right = Gradient(a, b, c, det, uvs[i0].x, uvs[i1].x, uvs[i2].x);

                int minX = Mathf.FloorToInt(Mathf.Min(a.x, Mathf.Min(b.x, c.x)) / CellSize), maxX = Mathf.FloorToInt(Mathf.Max(a.x, Mathf.Max(b.x, c.x)) / CellSize);
                int minZ = Mathf.FloorToInt(Mathf.Min(a.z, Mathf.Min(b.z, c.z)) / CellSize), maxZ = Mathf.FloorToInt(Mathf.Max(a.z, Mathf.Max(b.z, c.z)) / CellSize);
                for (int ix = minX; ix <= maxX; ix++)
                {
                    for (int iz = minZ; iz <= maxZ; iz++)
                    {
                        float x = (ix + 0.5f) * CellSize, z = (iz + 0.5f) * CellSize;
                        float u = ((x - a.x) * (c.z - a.z) - (c.x - a.x) * (z - a.z)) / det;
                        float v = ((b.x - a.x) * (z - a.z) - (x - a.x) * (b.z - a.z)) / det;
                        if (u < -1e-3f || v < -1e-3f || u + v > 1.001f) continue;
                        float y = a.y + u * (b.y - a.y) + v * (c.y - a.y);
                        Add(ix, iz, new Cell
                        {
                            Centre = new Vector3(x, y, z), SlopeX = rise.x, SlopeZ = rise.y, Kind = kind,
                            Up = HeadingOf(up), Right = HeadingOf(right)
                        });
                    }
                }
            }
        }

        private static Vector2 Gradient(Vector3 a, Vector3 b, Vector3 c, float det, float fa, float fb, float fc)
        {
            return new Vector2(
                ((fb - fa) * (c.z - a.z) - (fc - fa) * (b.z - a.z)) / det,
                ((fc - fa) * (b.x - a.x) - (fb - fa) * (c.x - a.x)) / det);
        }

        private static int HeadingOf(Vector2 v) =>
            Mathf.Abs(v.x) > Mathf.Abs(v.y) ? (v.x > 0f ? 1 : 3) : (v.y > 0f ? 0 : 2);

        private static long Column(int ix, int iz) => ((long)ix << 32) ^ (uint)iz;

        private void Add(int ix, int iz, Cell cell)
        {
            long key = Column(ix, iz);
            if (!m_ByColumn.TryGetValue(key, out List<int> column)) m_ByColumn[key] = column = new List<int>();
            foreach (int i in column)
            {
                if (Mathf.Abs(m_Cells[i].Centre.y - cell.Centre.y) < 0.5f) return; // the other half of the same tile
            }
            column.Add(m_Cells.Count);
            m_Cells.Add(cell);
        }

        /// <summary>Joins the tiles up. Call once, after every <see cref="AddTriangles"/>.</summary>
        public void Link()
        {
            // Whether a picture's top is at the top or the bottom of its texture coordinates depends on the importer: use
            // whichever way round joins up more of the track.
            int upright = LinkWith(false);
            if (LinkWith(true) <= upright) LinkWith(false);

            m_Ends.Clear();
            for (int i = 0; i < m_Cells.Count; i++)
            {
                if (m_Cells[i].LinkCount == 1) m_Ends.Add(i);
            }
            m_Ends.Sort((p, q) =>
            {
                Vector3 a = m_Cells[p].Centre, b = m_Cells[q].Centre;
                int order = Mathf.RoundToInt(a.x).CompareTo(Mathf.RoundToInt(b.x));
                if (order == 0) order = Mathf.RoundToInt(a.z).CompareTo(Mathf.RoundToInt(b.z));
                return order != 0 ? order : Mathf.RoundToInt(a.y).CompareTo(Mathf.RoundToInt(b.y));
            });
        }

        private int LinkWith(bool flipped)
        {
            foreach (Cell cell in m_Cells)
            {
                int up = flipped ? (cell.Up + 2) & 3 : cell.Up, down = (up + 2) & 3, right = cell.Right, left = (right + 2) & 3;
                switch (cell.Kind)
                {
                    case "straight": cell.Open = 1 << up | 1 << down; break;
                    case "turn": cell.Open = 1 << down | 1 << right; break;
                    case "end": cell.Open = 1 << down; break;
                    default: cell.Open = 1 << left | 1 << right | 1 << down; break;
                }
            }

            int links = 0;
            foreach (Cell cell in m_Cells)
            {
                int ix = Mathf.FloorToInt(cell.Centre.x / CellSize), iz = Mathf.FloorToInt(cell.Centre.z / CellSize);
                for (int h = 0; h < 4; h++)
                {
                    cell.Next[h] = -1;
                    if ((cell.Open & 1 << h) == 0) continue;
                    Vector3 d = Direction(h);
                    if (!m_ByColumn.TryGetValue(Column(ix + Mathf.RoundToInt(d.x), iz + Mathf.RoundToInt(d.z)), out List<int> column)) continue;
                    float height = cell.Edge(h).y;
                    foreach (int i in column)
                    {
                        if ((m_Cells[i].Open & 1 << ((h + 2) & 3)) == 0 || Mathf.Abs(m_Cells[i].Edge((h + 2) & 3).y - height) > 0.3f) continue;
                        cell.Next[h] = i;
                        links++;
                        break;
                    }
                }
            }
            return links;
        }

        /// <summary>The end nearest to a point (index into <see cref="Ends"/>), or -1 if there's none within <paramref name="range"/>.</summary>
        public int NearestEnd(Vector3 point, float range)
        {
            int best = -1;
            float bestDistance = range * range;
            for (int i = 0; i < m_Ends.Count; i++)
            {
                float d = (m_Cells[m_Ends[i]].Centre - point).sqrMagnitude;
                if (d > bestDistance) continue;
                bestDistance = d;
                best = i;
            }
            return best;
        }

        /// <summary>The way out of end <paramref name="end"/> (index into <see cref="Ends"/>).</summary>
        public int HeadingOut(int end)
        {
            Cell cell = m_Cells[m_Ends[end]];
            for (int h = 0; h < 4; h++)
            {
                if (cell.Next[h] >= 0) return h;
            }
            return 0;
        }

        // =====================================================================================
        // A ride
        // =====================================================================================

        /// <summary>One tile of a ride: in moving <see cref="In"/>, out moving <see cref="Out"/>.</summary>
        public struct Step
        {
            public int Cell, In, Out;
            /// <summary>Distance along the ride where this tile's part starts, and how long it is.</summary>
            public float Start, Length;
            /// <summary>Junction number of the ride (0, 1...), or -1.</summary>
            public int Junction;
            /// <summary>What was held for it.</summary>
            public Choice Held;
            /// <summary>From the middle of the tile (the first one) / to the middle of it (the last one).</summary>
            public bool FromMiddle, ToMiddle;
        }

        /// <summary>A ride along the rails from one end, worked out tile by tile as the junctions are decided.</summary>
        public sealed class Route
        {
            private readonly MineCartTracks m_Tracks;
            private readonly List<Step> m_Steps = new List<Step>();
            private int m_Last; // the step found last time

            /// <summary>How far the ride is worked out so far (meters).</summary>
            public float Length { get; private set; }

            /// <summary>The rails stop at <see cref="Length"/>.</summary>
            public bool Finished { get; private set; }

            /// <summary>Where it stops: index into <see cref="Ends"/> (once <see cref="Finished"/>).</summary>
            public int End { get; private set; } = -1;

            /// <summary>Junctions passed or decided so far.</summary>
            public int Junctions { get; private set; }

            public IReadOnlyList<Step> Steps => m_Steps;

            public Route(MineCartTracks tracks, int startEnd)
            {
                m_Tracks = tracks;
                int cell = tracks.m_Ends[startEnd];
                int heading = tracks.HeadingOut(startEnd);
                Append(new Step { Cell = cell, In = heading, Out = heading, Junction = -1, FromMiddle = true });
            }

            private void Append(Step step)
            {
                step.Start = Length;
                step.Length = m_Tracks.LengthOf(step);
                m_Steps.Add(step);
                Length += step.Length;
                if (step.Junction >= 0) Junctions = step.Junction + 1;
                if (step.ToMiddle)
                {
                    Finished = true;
                    End = m_Tracks.m_Ends.IndexOf(step.Cell);
                }
            }

            /// <summary>The next tile is a junction, so <see cref="Extend"/> needs a choice for it.</summary>
            public bool NextIsJunction => !Finished && NextCell(out int cell, out int heading) && m_Tracks.ExitCount(cell, heading) > 1;

            private bool NextCell(out int cell, out int heading)
            {
                Step last = m_Steps[m_Steps.Count - 1];
                heading = last.Out;
                cell = m_Tracks.m_Cells[last.Cell].Next[heading];
                return cell >= 0;
            }

            /// <summary>Adds the next tile. <paramref name="held"/> only matters at a junction.</summary>
            public void Extend(Choice held)
            {
                if (Finished || !NextCell(out int cell, out int heading)) return;
                int exits = m_Tracks.ExitCount(cell, heading);
                var step = new Step { Cell = cell, In = heading, Out = heading, Junction = -1 };
                if (exits == 0) step.ToMiddle = true;
                else step.Out = m_Tracks.ExitFor(cell, heading, held);
                if (exits > 1)
                {
                    step.Junction = Junctions;
                    step.Held = held;
                }
                Append(step);
            }

            /// <summary>Takes back everything from junction <paramref name="junction"/> on (it was decided differently after all).</summary>
            public void Rewind(int junction)
            {
                int at = m_Steps.FindIndex(s => s.Junction == junction);
                if (at < 0) return;
                Length = m_Steps[at].Start;
                m_Steps.RemoveRange(at, m_Steps.Count - at);
                Junctions = junction;
                Finished = false;
                End = -1;
                m_Last = 0;
            }

            /// <summary>What was held at junction <paramref name="junction"/>, if the ride got there.</summary>
            public bool TryGetHeld(int junction, out Choice held)
            {
                foreach (Step step in m_Steps)
                {
                    if (step.Junction != junction) continue;
                    held = step.Held;
                    return true;
                }
                held = Choice.Unknown;
                return false;
            }

            /// <summary>Is there a junction within <paramref name="distance"/> past <paramref name="from"/>, still undecided?</summary>
            public bool JunctionAhead(float from, float distance)
            {
                if (Finished || !NextCell(out int cell, out int heading)) return false;
                for (float at = Length; at - from <= distance; at += CellSize)
                {
                    int exits = m_Tracks.ExitCount(cell, heading);
                    if (exits > 1) return true;
                    if (exits == 0) return false;
                    heading = m_Tracks.ExitFor(cell, heading, Choice.None);
                    cell = m_Tracks.m_Cells[cell].Next[heading];
                }
                return false;
            }

            /// <summary>The point <paramref name="distance"/> along the ride. Before the start and past the end it carries straight on.</summary>
            public Vector3 PointAt(float distance)
            {
                Step first = m_Steps[0], last = m_Steps[m_Steps.Count - 1];
                if (distance <= 0f) return m_Tracks.PointOn(first, 0f) + m_Tracks.Along(first.Cell, first.In) * distance;
                if (distance >= Length) return m_Tracks.PointOn(last, last.Length) + m_Tracks.Along(last.Cell, last.Out) * (distance - Length);

                if (m_Last >= m_Steps.Count) m_Last = 0;
                while (m_Last > 0 && m_Steps[m_Last].Start > distance) m_Last--;
                while (m_Last < m_Steps.Count - 1 && m_Steps[m_Last].Start + m_Steps[m_Last].Length < distance) m_Last++;
                Step step = m_Steps[m_Last];
                return m_Tracks.PointOn(step, distance - step.Start);
            }
        }

        /// <summary>How many ways there are on from <paramref name="cell"/>, coming in moving <paramref name="heading"/> (not counting back).</summary>
        private int ExitCount(int cell, int heading)
        {
            int count = 0;
            for (int turn = 0; turn < 4; turn++)
            {
                if (turn != 2 && m_Cells[cell].Next[(heading + turn) & 3] >= 0) count++;
            }
            return count;
        }

        /// <summary>Right or left if that's held and there are rails that way; otherwise straight on, else right, else left.</summary>
        private int ExitFor(int cell, int heading, Choice held)
        {
            int[] next = m_Cells[cell].Next;
            int straight = heading & 3, right = (heading + 1) & 3, left = (heading + 3) & 3;
            if (held == Choice.Right && next[right] >= 0) return right;
            if (held == Choice.Left && next[left] >= 0) return left;
            return next[straight] >= 0 ? straight : next[right] >= 0 ? right : left;
        }

        /// <summary>One meter along <paramref name="heading"/> on this tile's slope.</summary>
        private Vector3 Along(int cell, int heading)
        {
            Vector3 d = Direction(heading);
            d.y = m_Cells[cell].SlopeX * d.x + m_Cells[cell].SlopeZ * d.z;
            return d / Mathf.Sqrt(d.x * d.x + d.y * d.y + d.z * d.z);
        }

        private float LengthOf(Step step)
        {
            if (step.In != step.Out) return Mathf.PI * 0.25f * CellSize; // a quarter circle round the tile's corner
            Cell cell = m_Cells[step.Cell];
            float length = (cell.Edge(step.Out) - cell.Edge((step.In + 2) & 3)).magnitude;
            return step.FromMiddle || step.ToMiddle ? length * 0.5f : length;
        }

        private Vector3 PointOn(Step step, float distance)
        {
            Cell cell = m_Cells[step.Cell];
            if (step.In == step.Out)
            {
                Vector3 from = step.FromMiddle ? cell.Centre : cell.Edge((step.In + 2) & 3);
                return from + Along(step.Cell, step.In) * distance;
            }
            // Round the corner between where it came in and where it goes out, like the rails in the picture.
            float radius = CellSize * 0.5f, angle = Mathf.Clamp01(distance / step.Length) * Mathf.PI * 0.5f;
            Vector3 forward = Direction(step.In) * radius, side = Direction(step.Out) * radius;
            return cell.Centre - forward + side - side * Mathf.Cos(angle) + forward * Mathf.Sin(angle);
        }
    }
}
