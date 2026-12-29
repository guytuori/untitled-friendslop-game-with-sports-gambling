using System.Collections.Generic;
using UnityEngine;

namespace Blocks.Gameplay.Core
{
    /// <summary>
    /// Uses a mesh as a volume, without a collider: is a point inside it? For things you fall into - <see cref="WaterVolume"/>
    /// and <see cref="DeathVolume"/> (2026-12-29; the code was WaterVolume's own before).
    ///
    /// A point is inside if, looking straight up from it, the first surface of the mesh it meets is a top (upward-facing)
    /// one - so blocks of any shape, stacked or not, all work, and a tunnel underneath is outside. Everything is in the mesh's
    /// own space, so an object that moves still works.
    /// </summary>
    public sealed class MeshVolume
    {
        private const float CellSize = 2f;

        private struct Face
        {
            public Vector3 A, B, C;
            public bool Up;
        }

        private readonly List<Face> m_Faces = new List<Face>();
        private readonly Dictionary<long, List<int>> m_Cells = new Dictionary<long, List<int>>();
        private bool m_BoxOnly;

        /// <summary>The mesh's box (its own space), a hair bigger.</summary>
        public Bounds Bounds { get; private set; }

        /// <summary>The volume of <paramref name="owner"/>'s mesh, or null (with a warning, headed <paramref name="tag"/>) if it has none.</summary>
        public static MeshVolume From(Component owner, string tag)
        {
            if (!owner.TryGetComponent(out MeshFilter filter) || filter.sharedMesh == null)
            {
                Debug.LogWarning($"[{tag}] '{owner.name}' has no mesh, so it does nothing.", owner);
                return null;
            }

            Mesh mesh = filter.sharedMesh;
            var volume = new MeshVolume();
            Bounds bounds = mesh.bounds;
            bounds.Expand(new Vector3(0.01f, 0.01f, 0.01f));
            volume.Bounds = bounds;

            if (!mesh.isReadable)
            {
                // Can't read the shape - treat the whole box as the volume (turn on Read/Write in the glb's import settings).
                Debug.LogWarning($"[{tag}] '{owner.name}''s mesh isn't readable (Read/Write off in its import settings), so its whole bounding box counts.", owner);
                volume.m_BoxOnly = true;
                return volume;
            }

            Vector3[] vertices = mesh.vertices;
            Vector3[] normals = mesh.normals;
            for (int sub = 0; sub < mesh.subMeshCount; sub++)
            {
                if (mesh.GetTopology(sub) == MeshTopology.Triangles) volume.AddTriangles(vertices, normals, mesh.GetTriangles(sub));
            }
            return volume;
        }

        /// <summary>A volume of these triangles (<see cref="From"/> does this for an object's mesh).</summary>
        public static MeshVolume FromTriangles(Vector3[] vertices, Vector3[] normals, int[] triangles, Bounds bounds)
        {
            var volume = new MeshVolume { Bounds = bounds };
            volume.AddTriangles(vertices, normals, triangles);
            return volume;
        }

        private void AddTriangles(Vector3[] vertices, Vector3[] normals, int[] triangles)
        {
            bool hasNormals = normals != null && normals.Length == vertices.Length;
            for (int t = 0; t + 2 < triangles.Length; t += 3)
            {
                Vector3 a = vertices[triangles[t]];
                Vector3 b = vertices[triangles[t + 1]];
                Vector3 c = vertices[triangles[t + 2]];

                Vector3 winding = Vector3.Cross(b - a, c - a);
                if (winding.sqrMagnitude < 1e-12f) continue;

                // Which way the face points: the imported normals if there are any (they survive the import's axis mirroring),
                // otherwise the winding.
                Vector3 normal = hasNormals
                    ? normals[triangles[t]] + normals[triangles[t + 1]] + normals[triangles[t + 2]]
                    : winding;
                float length = normal.magnitude;
                if (length < 1e-6f) continue;
                float up = normal.y / length;
                if (Mathf.Abs(up) < 0.1f) continue; // a side - doesn't matter for "what's above me"

                int index = m_Faces.Count;
                m_Faces.Add(new Face { A = a, B = b, C = c, Up = up > 0f });

                int minX = CellIndex(Mathf.Min(a.x, Mathf.Min(b.x, c.x))), maxX = CellIndex(Mathf.Max(a.x, Mathf.Max(b.x, c.x)));
                int minZ = CellIndex(Mathf.Min(a.z, Mathf.Min(b.z, c.z))), maxZ = CellIndex(Mathf.Max(a.z, Mathf.Max(b.z, c.z)));
                for (int cx = minX; cx <= maxX; cx++)
                {
                    for (int cz = minZ; cz <= maxZ; cz++)
                    {
                        long key = CellKey(cx, cz);
                        if (!m_Cells.TryGetValue(key, out List<int> list)) m_Cells[key] = list = new List<int>();
                        list.Add(index);
                    }
                }
            }
        }

        /// <summary>Is <paramref name="p"/> (in the mesh's own space) inside?</summary>
        public bool Contains(Vector3 p)
        {
            Vector3 min = Bounds.min, max = Bounds.max;
            if (p.x < min.x || p.x > max.x || p.z < min.z || p.z > max.z || p.y < min.y || p.y > max.y) return false;
            if (m_BoxOnly) return true;

            if (!m_Cells.TryGetValue(CellKey(CellIndex(p.x), CellIndex(p.z)), out List<int> faces)) return false;

            // The nearest surface straight above the point: a top means we're inside, a bottom means we're underneath.
            float nearest = float.MaxValue;
            bool nearestIsTop = false;
            foreach (int index in faces)
            {
                Face face = m_Faces[index];
                if (!TryHeightAt(face, p.x, p.z, out float height) || height < p.y) continue;
                if (height < nearest)
                {
                    nearest = height;
                    nearestIsTop = face.Up;
                }
            }
            return nearest < float.MaxValue && nearestIsTop;
        }

        private static int CellIndex(float v) => Mathf.FloorToInt(v / CellSize);

        private static long CellKey(int cx, int cz) => ((long)cx << 32) ^ (uint)cz;

        /// <summary>The face's height at (x, z), if (x, z) is over it (seen from above, edges included).</summary>
        private static bool TryHeightAt(Face face, float x, float z, out float height)
        {
            height = 0f;
            float d = (face.B.z - face.C.z) * (face.A.x - face.C.x) + (face.C.x - face.B.x) * (face.A.z - face.C.z);
            if (Mathf.Abs(d) < 1e-8f) return false;

            float u = ((face.B.z - face.C.z) * (x - face.C.x) + (face.C.x - face.B.x) * (z - face.C.z)) / d;
            float v = ((face.C.z - face.A.z) * (x - face.C.x) + (face.A.x - face.C.x) * (z - face.C.z)) / d;
            float w = 1f - u - v;
            const float e = -1e-4f;
            if (u < e || v < e || w < e) return false;

            height = u * face.A.y + v * face.B.y + w * face.C.y;
            return true;
        }
    }
}
