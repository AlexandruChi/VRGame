using System.Collections.Generic;
using UnityEngine;
#if UNITY_6000_0_OR_NEWER
using PhysicMat = UnityEngine.PhysicsMaterial;
using PhysicMaterialCombine = UnityEngine.PhysicsMaterialCombine;
#else
using PhysicMat = UnityEngine.PhysicMaterial;
#endif

// Shape-sorter game. Add this component by hand to the game surface (the table's leather "Play Area",
// which has a BoxCollider). On Play it builds everything on that surface:
//   - a solid box with 2 x columns shape holes (columns = 2..5), each hole a different shape picked at random from
//     the 20 kinds (no repeats),
//   - a red mat on each side of the box; the 7 cm shapes spawn on the mats in random colours: one per hole plus
//     half as many again of other shapes that have no hole (2x5 board: 15 shapes, 2x2: 6), all different.
//
// Detection (every physics step), the same whether a shape is placed gently, dropped, falls in on its own or is
// pushed in:
//   - the holes are real: each lid tile has a cut-out 5 mm wider than its shape all round and a pocket below it;
//   - each hole has one hole volume: the hole's shape, from the pocket floor up to `band` (default 2 cm) above the
//     entrance;
//   1. locate: the shape is on the hole whose volume holds most of it (or touches it at all);
//   2. identity: wrong shape = red, and nothing else is measured;
//   3. right shape, two separate checks (each can be switched off), either one passing = green, else orange:
//      - face check: for each face pair that fits (cube: any of its 3 axes, rectangle: up/down and ends, others:
//        top/bottom) with its axis roughly vertical and an end in the hole volume, project BOTH faces straight
//        down onto the hole; score = the worse of the two (share of the face over the opening and share of the
//        opening covered). Tilt moves the two faces apart, so it lowers the score on its own. >= `fitOverlap`;
//      - volume check: share of the shape's volume inside the hole volume. >= `volumeOverlap`;
//   4. nothing on a hole: white;
//   - a green shape that isn't held is guided into the hole (0.15 s). Grab it to take it out.
// Shapes off the board for 15 s go back to a free spot on a mat.
// "Show Debug" draws the hole volumes as blue wire outlines, and dots for the projected face points
// (green = over the hole, red = not).
public class ShapeSorterGame : MonoBehaviour
{
    [Range(2, 5)] public int columns = 5;   // grid is 2 rows x this many columns
    [Tooltip("Face check: how well the shape's two faces line up with the hole opening.")]
    public bool useFaceCheck = true;
    [Range(0.5f, 1f)] public float fitOverlap = 0.9f;
    [Tooltip("Volume check, a second way to turn green: share of the right shape's volume inside the hole volume.")]
    public bool useVolumeCheck = true;
    [Range(0.5f, 1f)] public float volumeOverlap = 0.9f;
    [Tooltip("The hole volume reaches this far above and below the hole entrance. It is used for both the colours and the snap.")]
    [Range(0.005f, 0.05f)] public float band = 0.02f;
    public bool showDebug;
    public bool spawnOnStart = true;

    const float Size = 0.07f;                       // every shape fits 7 cm
    const float SnapDuration = 0.15f;
    const float Spacing = 0.12f;                    // hole to hole
    const float LidTop = 0.12f;                     // box height
    const float Protrude = 0.015f;                  // a fitted shape sticks out 1.5 cm
    const float PocketDepth = Size - Protrude;      // so a shape in a hole rests on the pocket floor
    const float Clearance = 0.005f;                 // hole is 5 mm wider than its shape all round
    const float MatW = 0.3f, MatD = 0.4f, MatGap = 0.03f; // 3 x 4 spawn spots, 10 cm apart
    const float RespawnAfter = 15f;
    const int Grid = 10;                            // face sample grid (Grid x Grid, points outside the face dropped)

    public class Hole
    {
        public ShapeKind kind;
        public Transform t;               // on the lid surface at the hole centre, up = out of the box
        public Vector2[] outline;
        public Vector3[] zone;            // sample points over the outline, inside the band (local)
        public Renderer ring;
        public ShapeSorterPiece fitted;
        public Vector2[] cut;             // the real hole outline (shape + clearance)
        public Vector2[] samples;         // grid points inside the shape's outline (what a fitting face must cover)
        public float drawnBand;           // debug wire is built for this band
        public GameObject band;           // debug wire of the hole volume
        public TextMesh label;            // debug: current overlap %
        public float shown = -1f;         // face overlap shown this step (-1 = nothing on the hole)
        public float shownVolume = -1f;   // volume overlap shown this step (-1 = not checked)
    }

    enum Lamp { White, Red, Orange, Green }

    readonly List<Hole> holes = new List<Hole>();
    readonly List<ShapeSorterPiece> pieces = new List<ShapeSorterPiece>();
    readonly List<Vector3> spawnSpots = new List<Vector3>(); // 12 per mat, local to the box
    readonly List<Transform> debugDots = new List<Transform>();
    int dotsUsed;
    Transform box;
    Material template, white, green, red, orange, debugBand, debugIn, debugOut;

    // ------------------------------------------------------------------ the board (this object's top face)

    Bounds LocalBounds()
    {
        var bc = GetComponent<BoxCollider>();
        if (bc != null) return new Bounds(bc.center, bc.size);
        var mf = GetComponent<MeshFilter>();
        return mf != null && mf.sharedMesh != null ? mf.sharedMesh.bounds : new Bounds(Vector3.zero, Vector3.one);
    }

    Vector3 TopCenter { get { var b = LocalBounds(); return transform.TransformPoint(b.center + Vector3.up * b.extents.y); } }

    bool OnBoard(Vector3 pos)
    {
        var b = LocalBounds();
        Vector3 d = pos - TopCenter;
        Vector3 e = Vector3.Scale(b.extents, transform.lossyScale);
        return Mathf.Abs(Vector3.Dot(d, transform.right)) <= Mathf.Abs(e.x)
            && Mathf.Abs(Vector3.Dot(d, transform.forward)) <= Mathf.Abs(e.z)
            && Vector3.Dot(d, transform.up) > -0.05f;
    }

    // ------------------------------------------------------------------ setup

    void Start()
    {
        var r = GetComponent<Renderer>();
        template = r != null ? r.sharedMaterial : null;
        white = Mat(new Color(0.95f, 0.93f, 0.88f));
        green = Mat(new Color(0.15f, 0.85f, 0.25f));
        red = Mat(new Color(0.9f, 0.1f, 0.08f));
        orange = Mat(new Color(1f, 0.55f, 0.05f));
        // Debug is drawn as thin wire edges, so it never hides anything (no transparent shader needed on Quest).
        debugBand = Mat(new Color(0.2f, 0.6f, 1f));
        debugIn = Mat(new Color(0.1f, 1f, 0.2f));
        debugOut = Mat(new Color(1f, 0.1f, 0.1f));
        BuildBox();
        if (spawnOnStart) SpawnPieces();
    }

    // Builds (or rebuilds) the box with 2 x columns holes, one shape kind each, and the two mats.
    [ContextMenu("Build Box")]
    public void BuildBox()
    {
        ClearPieces();
        if (box != null) Destroy(box.gameObject);
        holes.Clear();
        spawnSpots.Clear();
        debugDots.Clear();

        int cols = Mathf.Clamp(columns, 2, 5), rows = 2;
        var half = new Vector2(cols * Spacing / 2 + 0.015f, rows * Spacing / 2 + 0.02f);
        box = new GameObject("Shape Sorter").transform; // not a child: the surface is scaled
        box.SetPositionAndRotation(TopCenter, Quaternion.LookRotation(transform.forward, transform.up));

        // Box, same look as before: a walnut body (1 cm inset) under a 2 cm mahogany lid that overhangs it.
        // Built from parts that only touch, never overlap: a solid base up to the pocket floors, thin walls up to the
        // lid, the lid's outer frame, and one lid tile per hole with a real cut-out and pocket walls (mesh colliders).
        // Everything is closed, so nothing gets stuck inside.
        // Slippery box surfaces, so a shape resting on a hole edge slides in or off instead of wedging there.
        slippery = new PhysicMat { dynamicFriction = 0.1f, staticFriction = 0.1f, frictionCombine = PhysicMaterialCombine.Minimum };
        var wood = Mat(new Color(0.25f, 0.13f, 0.07f));
        var lidWood = Mat(new Color(0.42f, 0.16f, 0.09f));
        const float lidT = 0.02f, inset = 0.01f;
        float floorY = LidTop - PocketDepth, wallTop = LidTop - lidT;
        float gx = cols * Spacing / 2, gz = rows * Spacing / 2; // tile grid
        float bx = half.x - inset, bz = half.y - inset;         // body
        Block("Base", -bx, bx, 0f, floorY, -bz, bz, wood);
        foreach (var sx in new[] { -1f, 1f })
        {
            Block("Wall", Mathf.Min(sx * gx, sx * bx), Mathf.Max(sx * gx, sx * bx), floorY, wallTop, -bz, bz, wood);
            Block("Lid Frame", Mathf.Min(sx * gx, sx * half.x), Mathf.Max(sx * gx, sx * half.x), wallTop, LidTop, -half.y, half.y, lidWood);
        }
        foreach (var sz in new[] { -1f, 1f })
        {
            Block("Wall", -gx, gx, floorY, wallTop, Mathf.Min(sz * gz, sz * bz), Mathf.Max(sz * gz, sz * bz), wood);
            Block("Lid Frame", -gx, gx, wallTop, LidTop, Mathf.Min(sz * gz, sz * half.y), Mathf.Max(sz * gz, sz * half.y), lidWood);
        }

        // Red mats left and right, 12 spawn spots each (3 x 4); at most 15 of the 24 get used, so positions vary.
        var carpet = Mat(new Color(0.55f, 0.04f, 0.06f));
        foreach (var side in new[] { -1f, 1f })
        {
            float cx = side * (half.x + MatGap + MatW / 2);
            Cube("Spawn Mat", new Vector3(cx, 0.003f, 0), new Vector3(MatW, 0.006f, MatD), carpet);
            for (int i = 0; i < 3; i++)      // 10 cm apart: shapes (up to 9.9 cm across turned) never overlap
                for (int j = 0; j < 4; j++)
                    spawnSpots.Add(new Vector3(cx + (i - 1) * MatW / 3, 0.006f, (j - 1.5f) * MatD / 4));
        }

        // Unique shape per hole.
        var kinds = new List<ShapeKind>((ShapeKind[])System.Enum.GetValues(typeof(ShapeKind)));
        Shuffle(kinds);

        var holeMat = Mat(new Color(0.2f, 0.1f, 0.05f)); // pocket floor: dark wood, not black
        for (int i = 0; i < rows * cols; i++)
        {
            int c = i % cols, r = i / cols;
            var h = new Hole { kind = kinds[i], outline = ShapeSorterMeshes.Outline(kinds[i]) };
            var zone = new List<Vector3>();
            foreach (var y in new[] { -PocketDepth * 0.8f, -PocketDepth * 0.4f, 0f, band / 2 })
                zone.AddRange(Samples(h.outline, (u, v) => new Vector3(u, y, v), 5));
            h.zone = zone.ToArray();
            h.t = new GameObject(h.kind + " Hole").transform;
            h.t.SetParent(box, false);
            h.t.localPosition = new Vector3((c - (cols - 1) / 2f) * Spacing, LidTop, (r - 0.5f) * Spacing);

            var cut = ShapeSorterMeshes.Offset(h.outline, Clearance);
            var tile = Child("Lid Tile", h.t, ShapeSorterMeshes.HoleTile(cut, Spacing / 2, PocketDepth), lidWood);
            var tc = tile.AddComponent<MeshCollider>();
            tc.sharedMesh = tile.GetComponent<MeshFilter>().sharedMesh;
            tc.sharedMaterial = slippery;
            Child("Pocket Floor", h.t, ShapeSorterMeshes.Flat(cut, -PocketDepth + 0.0008f), holeMat);
            h.ring = Child("Ring", h.t, ShapeSorterMeshes.Ring(h.outline, Clearance + 0.001f, Clearance + 0.008f, 0.0012f), white).GetComponent<Renderer>();

            // Debug: the hole volume (hole shape, from the pocket floor to band above the entrance) as a blue wire outline.
            h.cut = cut;
            var hs = Samples(h.outline, (u, v) => new Vector3(u, 0, v));
            h.samples = new Vector2[hs.Length];
            for (int k = 0; k < hs.Length; k++) h.samples[k] = new Vector2(hs[k].x, hs[k].z);
            h.band = new GameObject("Debug Hole Volume");
            h.band.transform.SetParent(h.t, false);
            WirePrism(h.band.transform, cut, -PocketDepth, band, debugBand);
            h.drawnBand = band;
            h.band.SetActive(false);
            h.label = Label(h.t, Vector3.up * 0.06f);
            holes.Add(h);
        }
    }

    // Deletes all shapes (also the ones in holes) and spawns one per hole plus 50% extra shapes with no hole
    // (rounded up, all different) on the mats, random colours.
    [ContextMenu("Spawn Pieces")]
    public void SpawnPieces()
    {
        ClearPieces();
        var others = new List<ShapeKind>((ShapeKind[])System.Enum.GetValues(typeof(ShapeKind)));
        foreach (var h in holes)
        {
            pieces.Add(CreatePiece(h.kind));
            others.Remove(h.kind);
        }
        Shuffle(others);
        int extra = Mathf.Min(Mathf.CeilToInt(holes.Count * 1.5f) - holes.Count, others.Count);
        for (int i = 0; i < extra; i++) pieces.Add(CreatePiece(others[i]));
    }

    public void ClearPieces()
    {
        foreach (var h in holes) h.fitted = null;
        foreach (var p in pieces) if (p != null) Destroy(p.gameObject);
        pieces.Clear();
    }

    ShapeSorterPiece CreatePiece(ShapeKind kind)
    {
        var go = new GameObject(kind + " Shape");
        go.SetActive(false); // finish building before the grab components wake up
        var mesh = ShapeSorterMeshes.Prism(ShapeSorterMeshes.Outline(kind), Size, kind == ShapeKind.Circle || kind == ShapeKind.Oval);
        go.AddComponent<MeshFilter>().sharedMesh = mesh;
        go.AddComponent<MeshRenderer>().sharedMaterial = Mat(Random.ColorHSV(0f, 1f, 0.5f, 0.9f, 0.6f, 1f));
        AddColliders(go, kind, mesh);
        var rb = go.AddComponent<Rigidbody>();
        rb.mass = 0.15f;
        rb.interpolation = RigidbodyInterpolation.Interpolate;
        rb.collisionDetectionMode = CollisionDetectionMode.ContinuousSpeculative; // fast drops don't pass through

        var piece = go.AddComponent<ShapeSorterPiece>();
        piece.kind = kind;
        ShapeSorterPiece.MakeGrabbable(go);
        go.SetActive(true);
        PlaceOnMat(piece);
        return piece;
    }

    // Convex colliders: one for convex shapes; concave shapes (star, cross, heart, moon, arch...) use convex parts.
    static void AddColliders(GameObject go, ShapeKind kind, Mesh mesh)
    {
        var parts = ShapeSorterMeshes.Parts(kind);
        if (parts != null)
        {
            foreach (var part in parts) ConvexPart(go, part);
            return;
        }
        var c = go.AddComponent<MeshCollider>();
        c.sharedMesh = mesh;
        c.convex = true;
    }

    static void ConvexPart(GameObject go, Vector2[] outline)
    {
        var part = new GameObject("Collider");
        part.transform.SetParent(go.transform, false);
        var c = part.AddComponent<MeshCollider>();
        c.sharedMesh = ShapeSorterMeshes.Prism(outline, Size, false);
        c.convex = true;
    }

    // A random free spawn spot on either mat (free = no other shape near it), random turn.
    void PlaceOnMat(ShapeSorterPiece piece)
    {
        var free = new List<Vector3>();
        foreach (var s in spawnSpots)
        {
            Vector3 w = box.TransformPoint(s);
            bool taken = false;
            foreach (var other in pieces)
                if (other != null && other != piece && Vector3.Distance(other.transform.position, w) < 0.06f) { taken = true; break; }
            if (!taken) free.Add(w);
        }
        bool found = free.Count > 0;
        Vector3 spot = found ? free[Random.Range(0, free.Count)] : box.TransformPoint(spawnSpots[Random.Range(0, spawnSpots.Count)]);
        Vector3 pos = spot + box.up * (Size / 2 + (found ? 0.005f : 0.15f)); // all full: drop on top
        Quaternion rot = Quaternion.AngleAxis(Random.Range(0f, 360f), box.up) * box.rotation;

        var rb = piece.GetComponent<Rigidbody>();
        rb.isKinematic = false;
#if UNITY_6000_0_OR_NEWER
        rb.linearVelocity = Vector3.zero;
#else
        rb.velocity = Vector3.zero;
#endif
        rb.angularVelocity = Vector3.zero;
        piece.transform.SetPositionAndRotation(pos, rot);
        rb.position = pos;
        rb.rotation = rot;
        piece.outsideTime = 0f;
    }

    // ------------------------------------------------------------------ game logic

    void FixedUpdate()
    {
        if (box == null) return;
        var lights = new Lamp[holes.Count];
        foreach (var h in holes) { h.shown = -1f; h.shownVolume = -1f; }
        dotsUsed = 0;

        foreach (var p in pieces)
        {
            if (p == null) continue;
            bool held = p.IsHeld;

            if (p.fitted != null && held) { p.fitted.fitted = null; p.fitted = null; p.snapTime = -1f; } // grabbed out
            if (p.fitted != null) { StepSnap(p); continue; }

            // 1. Which hole is the shape on? 2. Right shape? (no: red, nothing else is measured)
            // 3. Face check and volume check: either passes = green, else orange. 4. Green and let go: snap.
            int i = Locate(p);
            if (i >= 0)
            {
                var h = holes[i];
                Lamp l = Lamp.Red;
                if (p.kind == h.kind)
                {
                    bool fits = false;
                    if (useFaceCheck)
                    {
                        float overlap = FaceOverlap(p, h);
                        h.shown = Mathf.Max(h.shown, overlap);
                        fits = overlap >= fitOverlap;
                    }
                    if (useVolumeCheck)
                    {
                        float volume = VolumeScore(p, h);
                        h.shownVolume = Mathf.Max(h.shownVolume, volume);
                        fits |= volume >= volumeOverlap;
                    }
                    l = fits ? Lamp.Green : Lamp.Orange;
                }
                if (h.fitted == null && l > lights[i]) lights[i] = l;
                // Guided snap: green and let go.
                if (l == Lamp.Green && h.fitted == null && !held) StartSnap(p, h);
            }

            if (!held && !OnBoard(p.transform.position))
            {
                p.outsideTime += Time.fixedDeltaTime;
                if (p.outsideTime > RespawnAfter) PlaceOnMat(p);
            }
            else p.outsideTime = 0f;
        }

        for (int i = 0; i < holes.Count; i++)
        {
            var l = holes[i].fitted != null ? Lamp.Green : lights[i];
            var m = l == Lamp.Green ? green : l == Lamp.Orange ? orange : l == Lamp.Red ? red : white;
            if (holes[i].ring.sharedMaterial != m) holes[i].ring.sharedMaterial = m;
            if (holes[i].band.activeSelf != showDebug) holes[i].band.SetActive(showDebug);
            if (holes[i].label != null)
            {
                holes[i].label.gameObject.SetActive(showDebug);
                var h = holes[i];
                // Rounded down, so "90%" really means 90% or more.
                string text = "";
                if (h.shown >= 0f) text = "F " + Mathf.FloorToInt(h.shown * 100f) + "%";
                if (h.shownVolume >= 0f) text += (text == "" ? "" : " / ") + "V " + Mathf.FloorToInt(h.shownVolume * 100f) + "%";
                h.label.text = h.fitted != null ? "fitted" : text == "" ? "-" : text;
            }
            if (holes[i].drawnBand != band) // slider moved: redraw the debug wire
            {
                holes[i].drawnBand = band;
                foreach (Transform e in holes[i].band.transform) Destroy(e.gameObject);
                WirePrism(holes[i].band.transform, holes[i].cut, -PocketDepth, band, debugBand);
            }
        }
        for (int i = dotsUsed; i < debugDots.Count; i++)
            if (debugDots[i].gameObject.activeSelf) debugDots[i].gameObject.SetActive(false);
    }

    // The faces that fit a hole, as (axis through the face, local sample points on the face plane).
    // A face that fits a hole: the axis through it, sample points on it and its outline (shape space, face plane
    // through the centre; the face itself is half the size away along the axis).
    // Cube: all 3 axes. Rectangle: top/bottom and the 7 x 3.5 cm ends. Others: top/bottom.
    struct Face { public Vector3 axis; public Vector3[] points, outline; }

    static readonly Dictionary<ShapeKind, Face[]> faces = new Dictionary<ShapeKind, Face[]>();

    static Face[] Faces(ShapeKind k)
    {
        if (faces.TryGetValue(k, out var f)) return f;
        var o = ShapeSorterMeshes.Outline(k);
        Face Make(Vector3 axis, System.Func<float, float, Vector3> place)
        {
            var poly = new Vector3[o.Length];
            for (int i = 0; i < o.Length; i++) poly[i] = place(o[i].x, o[i].y);
            return new Face { axis = axis, points = Samples(o, place), outline = poly };
        }
        var top = Make(Vector3.up, (u, v) => new Vector3(u, 0, v));
        if (k == ShapeKind.Square)
            f = new[] { top, Make(Vector3.right, (u, v) => new Vector3(0, u, v)), Make(Vector3.forward, (u, v) => new Vector3(u, v, 0)) };
        else if (k == ShapeKind.Rectangle) // end face: 7 cm (y) x 3.5 cm (z); in the hole it lies 7 along x
            f = new[] { top, Make(Vector3.right, (u, v) => new Vector3(0, u, v)) };
        else
            f = new[] { top };
        faces[k] = f;
        return f;
    }

    // Grid points inside the outline, mapped into 3D by place(u, v).
    static Vector3[] Samples(Vector2[] outline, System.Func<float, float, Vector3> place, int grid = Grid)
    {
        var b = ShapeSorterMeshes.Bounds(outline);
        var list = new List<Vector3>();
        for (int i = 0; i < grid; i++)
            for (int j = 0; j < grid; j++)
            {
                var q = new Vector2(Mathf.Lerp(b.xMin, b.xMax, (i + 0.5f) / grid), Mathf.Lerp(b.yMin, b.yMax, (j + 0.5f) / grid));
                if (Inside(outline, q)) list.Add(place(q.x, q.y));
            }
        return list.ToArray();
    }

    // The hole this shape is on, or -1: the hole holding most of the shape's volume (its hole volume reaches from
    // the pocket floor to `band` above the entrance), or else the hole whose volume touches any part of the shape
    // (e.g. a shape lying across it). This only finds the hole; nothing is scored here.
    int Locate(ShapeSorterPiece p)
    {
        int best = -1;
        float most = 0f;
        for (int i = 0; i < holes.Count; i++)
        {
            Vector3 local = holes[i].t.InverseTransformPoint(p.transform.position);
            if (new Vector2(local.x, local.z).sqrMagnitude > 0.1f * 0.1f || local.y > 0.1f) continue; // not near
            float v = VolumeScore(p, holes[i]);
            if (v > most) { most = v; best = i; }
        }
        if (best >= 0) return best;

        var cols = p.GetComponentsInChildren<Collider>();
        for (int i = 0; i < holes.Count; i++)
        {
            var h = holes[i];
            Vector3 local = h.t.InverseTransformPoint(p.transform.position);
            if (new Vector2(local.x, local.z).sqrMagnitude > 0.1f * 0.1f || local.y > 0.1f) continue;
            foreach (var z in h.zone)
            {
                Vector3 w = h.t.TransformPoint(z);
                foreach (var col in cols) // point inside any part of the shape
                    if (!col.isTrigger && (col.ClosestPoint(w) - w).sqrMagnitude < 1e-8f) return i;
            }
        }
        return -1;
    }

    // Face check (right shape only): for each face pair that fits the hole, with its axis roughly vertical and
    // either face centre in the hole volume, project BOTH faces straight down onto the hole; the pair scores the
    // worse of the two. Returns the best pair's score (0 if none qualifies, e.g. lying on its side).
    float FaceOverlap(ShapeSorterPiece p, Hole h)
    {
        float best = 0f;
        Vector3 up = box.up;
        foreach (var face in Faces(p.kind))
        {
            Vector3 axis = p.transform.TransformDirection(face.axis);
            if (Mathf.Abs(Vector3.Dot(axis, up)) < 0.5f) continue; // this axis is lying sideways
            Vector3 c = p.transform.position, half = axis * (Size / 2);
            Vector3 la = h.t.InverseTransformPoint(c - half), lb = h.t.InverseTransformPoint(c + half);
            bool aIn = la.y >= -PocketDepth - 0.005f && la.y <= band && new Vector2(la.x, la.z).sqrMagnitude < Size * Size;
            bool bIn = lb.y >= -PocketDepth - 0.005f && lb.y <= band && new Vector2(lb.x, lb.z).sqrMagnitude < Size * Size;
            if (!aIn && !bIn) continue;
            best = Mathf.Max(best, Mathf.Min(FaceScore(p, face, -1f, h), FaceScore(p, face, 1f, h)));
        }
        return best;
    }

    // How well one face (sign = which end of the axis) projected straight down matches the hole:
    // the smaller of "share of the face over the hole opening" and "share of the hole covered by the face".
    float FaceScore(ShapeSorterPiece p, Face face, float sign, Hole h)
    {
        Vector3 offset = face.axis * sign * (Size / 2);
        int over = 0;
        foreach (var pt in face.points)
        {
            Vector3 l = h.t.InverseTransformPoint(p.transform.TransformPoint(pt + offset));
            bool hit = Inside(h.cut, new Vector2(l.x, l.z));
            if (hit) over++;
            if (showDebug) Dot(h.t.TransformPoint(new Vector3(l.x, 0.003f, l.z)), hit);
        }
        var poly = new Vector2[face.outline.Length];
        for (int i = 0; i < poly.Length; i++)
        {
            Vector3 l = h.t.InverseTransformPoint(p.transform.TransformPoint(face.outline[i] + offset));
            poly[i] = new Vector2(l.x, l.z);
        }
        int covered = 0;
        foreach (var q in h.samples) if (Inside(poly, q)) covered++;
        return Mathf.Min((float)over / face.points.Length, (float)covered / h.samples.Length);
    }

    // ------------------------------------------------------------------ volume check

    static readonly Dictionary<ShapeKind, Vector3[]> volumePoints = new Dictionary<ShapeKind, Vector3[]>();

    // Points filling the shape (its outline grid at 5 heights), in shape space.
    static Vector3[] VolumePoints(ShapeKind k)
    {
        if (volumePoints.TryGetValue(k, out var pts)) return pts;
        var list = new List<Vector3>();
        for (int layer = 0; layer < 5; layer++)
        {
            float y = -Size / 2 + (layer + 0.5f) * Size / 5;
            list.AddRange(Samples(ShapeSorterMeshes.Outline(k), (u, v) => new Vector3(u, y, v)));
        }
        return volumePoints[k] = list.ToArray();
    }

    // Share of the shape's volume inside the hole volume (the cut-out outline from the pocket floor up to `band`).
    // A shape sitting down in its hole scores about 100%; one resting on the lid at most band / 7 cm.
    float VolumeScore(ShapeSorterPiece p, Hole h)
    {
        var pts = VolumePoints(p.kind);
        int inside = 0;
        foreach (var pt in pts)
        {
            Vector3 l = h.t.InverseTransformPoint(p.transform.TransformPoint(pt));
            if (l.y >= -PocketDepth - 0.005f && l.y <= band && Inside(h.cut, new Vector2(l.x, l.z))) inside++;
        }
        return (float)inside / pts.Length;
    }

    static bool Inside(Vector2[] poly, Vector2 q)
    {
        bool inside = false;
        for (int i = 0, j = poly.Length - 1; i < poly.Length; j = i++)
            if ((poly[i].y > q.y) != (poly[j].y > q.y) &&
                q.x < (poly[j].x - poly[i].x) * (q.y - poly[i].y) / (poly[j].y - poly[i].y) + poly[i].x)
                inside = !inside;
        return inside;
    }

    // ------------------------------------------------------------------ guided snap

    void StartSnap(ShapeSorterPiece p, Hole h)
    {
        h.fitted = p;
        p.fitted = h;
        var rb = p.GetComponent<Rigidbody>();
        rb.isKinematic = true;

        Quaternion best = h.t.rotation;
        float bestAngle = float.MaxValue;
        foreach (var q in FitRotations(p.kind))
        {
            var candidate = h.t.rotation * q;
            float a = Quaternion.Angle(candidate, p.transform.rotation);
            if (a < bestAngle) { bestAngle = a; best = candidate; }
        }
        p.snapFromPos = rb.position;
        p.snapFromRot = rb.rotation;
        p.snapToPos = h.t.position + h.t.up * (Protrude - Size / 2);
        p.snapToRot = best;
        p.snapTime = 0f;
    }

    void StepSnap(ShapeSorterPiece p)
    {
        if (p.snapTime < 0f) return;
        p.snapTime += Time.fixedDeltaTime;
        float k = Mathf.SmoothStep(0f, 1f, Mathf.Clamp01(p.snapTime / SnapDuration));
        var rb = p.GetComponent<Rigidbody>();
        rb.MovePosition(Vector3.Lerp(p.snapFromPos, p.snapToPos, k));
        rb.MoveRotation(Quaternion.Slerp(p.snapFromRot, p.snapToRot, k));
        if (k >= 1f) { p.snapTime = -1f; rb.isKinematic = false; } // now it just rests in its pocket
    }

    // Every rotation (relative to the hole) in which the shape fits it.
    static List<Quaternion> FitRotations(ShapeKind k)
    {
        var list = new List<Quaternion>();
        if (k == ShapeKind.Square || k == ShapeKind.Rectangle)
        {
            // All 24 right-angle turns; the rectangle keeps those where its outline lines up with the hole.
            var ups = new[] { Quaternion.identity, Quaternion.Euler(180, 0, 0), Quaternion.Euler(90, 0, 0), Quaternion.Euler(-90, 0, 0), Quaternion.Euler(0, 0, 90), Quaternion.Euler(0, 0, -90) };
            var size = k == ShapeKind.Rectangle ? new Vector3(Size, Size, Size / 2) : Vector3.one * Size;
            foreach (var u in ups)
                for (int i = 0; i < 4; i++)
                {
                    var q = Quaternion.AngleAxis(i * 90f, Vector3.up) * u;
                    Vector3 e = q * size;
                    if (Mathf.Abs(Mathf.Abs(e.x) - Size) < 0.001f && Mathf.Abs(Mathf.Abs(e.z) - size.z) < 0.001f) list.Add(q);
                }
            return list;
        }
        int n = ShapeSorterMeshes.Symmetry(k);
        if (n == 0) n = 72; // round: any turn, in 5 degree steps
        foreach (var b in new[] { Quaternion.identity, Quaternion.AngleAxis(180, Vector3.forward) }) // upright or upside down
            for (int i = 0; i < n; i++)
                list.Add(Quaternion.AngleAxis(i * 360f / n, Vector3.up) * b);
        return list;
    }

    // ------------------------------------------------------------------ helpers

    // Debug: a small dot at a projected face point (pooled).
    void Dot(Vector3 pos, bool hit)
    {
        if (dotsUsed == debugDots.Count)
        {
            var go = GameObject.CreatePrimitive(PrimitiveType.Sphere);
            DestroyImmediate(go.GetComponent<Collider>());
            go.name = "Debug Dot";
            go.transform.SetParent(box, false);
            go.transform.localScale = Vector3.one * 0.004f;
            go.GetComponent<Renderer>().shadowCastingMode = UnityEngine.Rendering.ShadowCastingMode.Off;
            debugDots.Add(go.transform);
        }
        var t = debugDots[dotsUsed++];
        t.gameObject.SetActive(true);
        t.position = pos;
        var r = t.GetComponent<Renderer>();
        var m = hit ? debugIn : debugOut;
        if (r.sharedMaterial != m) r.sharedMaterial = m;
    }

    static void Shuffle<T>(List<T> list)
    {
        for (int i = list.Count - 1; i > 0; i--)
        {
            int j = Random.Range(0, i + 1);
            (list[i], list[j]) = (list[j], list[i]);
        }
    }

    Material Mat(Color c)
    {
        var m = template != null ? new Material(template) : new Material(Shader.Find("Universal Render Pipeline/Lit"));
        m.mainTexture = null;
        if (m.HasProperty("_BaseMap")) m.SetTexture("_BaseMap", null);
        if (m.HasProperty("_BaseColor")) m.SetColor("_BaseColor", c);
        m.color = c;
        return m;
    }

    // Debug labels face the camera.
    void LateUpdate()
    {
        var cam = Camera.main;
        if (!showDebug || cam == null) return;
        foreach (var h in holes)
            if (h.label != null)
                h.label.transform.rotation = Quaternion.LookRotation(h.label.transform.position - cam.transform.position);
    }

    // Debug: a small world-space text.
    static TextMesh Label(Transform parent, Vector3 localPos)
    {
#if UNITY_2022_2_OR_NEWER
        var font = Resources.GetBuiltinResource<Font>("LegacyRuntime.ttf");
#else
        var font = Resources.GetBuiltinResource<Font>("Arial.ttf");
#endif
        if (font == null) return null;
        var go = new GameObject("Debug Overlap");
        go.transform.SetParent(parent, false);
        go.transform.localPosition = localPos;
        var t = go.AddComponent<TextMesh>();
        t.font = font;
        t.GetComponent<MeshRenderer>().sharedMaterial = font.material;
        t.fontSize = 48;
        t.characterSize = 0.004f;
        t.anchor = TextAnchor.MiddleCenter;
        t.color = Color.white;
        go.SetActive(false);
        return t;
    }

    // Debug: a thin bar from a to b (local to parent), no collider.
    static void Edge(Transform parent, Vector3 a, Vector3 b, Material mat)
    {
        if ((b - a).sqrMagnitude < 1e-8f) return;
        var go = GameObject.CreatePrimitive(PrimitiveType.Cube);
        DestroyImmediate(go.GetComponent<Collider>());
        go.name = "Edge";
        go.transform.SetParent(parent, false);
        go.transform.localPosition = (a + b) / 2;
        go.transform.localRotation = Quaternion.LookRotation(b - a);
        go.transform.localScale = new Vector3(0.0015f, 0.0015f, (b - a).magnitude);
        var r = go.GetComponent<Renderer>();
        r.sharedMaterial = mat;
        r.shadowCastingMode = UnityEngine.Rendering.ShadowCastingMode.Off;
    }

    // Debug: an outline as wire, at y0 and y1, with uprights at the corners (every few points on round outlines).
    static void WirePrism(Transform parent, Vector2[] o, float y0, float y1, Material mat)
    {
        int step = o.Length > 12 ? o.Length / 8 : 1;
        for (int k = 0; k < o.Length; k++)
        {
            Vector2 a = o[k], b = o[(k + 1) % o.Length];
            Edge(parent, new Vector3(a.x, y0, a.y), new Vector3(b.x, y0, b.y), mat);
            Edge(parent, new Vector3(a.x, y1, a.y), new Vector3(b.x, y1, b.y), mat);
            if (k % step == 0) Edge(parent, new Vector3(a.x, y0, a.y), new Vector3(a.x, y1, a.y), mat);
        }
    }

    // Solid box part between the given local coordinates.
    PhysicMat slippery;

    void Block(string name, float x0, float x1, float y0, float y1, float z0, float z1, Material mat) =>
        Cube(name, new Vector3((x0 + x1) / 2, (y0 + y1) / 2, (z0 + z1) / 2), new Vector3(x1 - x0, y1 - y0, z1 - z0), mat);

    void Cube(string name, Vector3 localPos, Vector3 size, Material mat)
    {
        var go = GameObject.CreatePrimitive(PrimitiveType.Cube); // keeps its BoxCollider: solid
        go.name = name;
        go.transform.SetParent(box, false);
        go.transform.localPosition = localPos;
        go.transform.localScale = size;
        go.GetComponent<Renderer>().sharedMaterial = mat;
        go.GetComponent<Collider>().sharedMaterial = slippery;
    }

    static GameObject Child(string name, Transform parent, Mesh mesh, Material mat)
    {
        var go = new GameObject(name);
        go.transform.SetParent(parent, false);
        go.AddComponent<MeshFilter>().sharedMesh = mesh;
        go.AddComponent<MeshRenderer>().sharedMaterial = mat;
        return go;
    }
}

public static class ShapeSorterMeshes
{
    static readonly Dictionary<ShapeKind, Vector2[]> outlines = new Dictionary<ShapeKind, Vector2[]>();

    public static int Symmetry(ShapeKind k)
    {
        switch (k)
        {
            case ShapeKind.Circle: return 0; // round: any turn
            case ShapeKind.Square: return 4;
            case ShapeKind.Triangle: return 3;
            case ShapeKind.Star: return 5;
            case ShapeKind.Hexagon: return 6;
            case ShapeKind.Cross: return 4;
            case ShapeKind.Pentagon: return 5;
            case ShapeKind.Rectangle: return 2;
            case ShapeKind.Diamond: return 2;
            case ShapeKind.FourStar: return 4;
            case ShapeKind.Oval: return 2;
            case ShapeKind.Octagon: return 8;
            default: return 1;
        }
    }

    static readonly Dictionary<ShapeKind, List<Vector2[]>> parts = new Dictionary<ShapeKind, List<Vector2[]>>();

    // Convex pieces that together make up a concave shape (for its colliders), or null for a convex shape.
    public static List<Vector2[]> Parts(ShapeKind k)
    {
        Outline(k);
        return parts[k];
    }

    // Every outline fits 7 cm, runs counter-clockwise and is mirror-symmetric across its z axis (so a shape
    // flipped upside down still fits). To add a shape: add it to ShapeKind, give it an outline here (and its
    // convex parts if it is concave), and its turn symmetry in Symmetry() if it has one.
    public static Vector2[] Outline(ShapeKind k)
    {
        if (outlines.TryGetValue(k, out var o)) return o;
        const float r = 0.035f; // half of 7 cm
        List<Vector2[]> pp = null;
        switch (k)
        {
            case ShapeKind.Circle: o = Regular(32, r, 0f); break;                          // 7 cm across
            case ShapeKind.Square: o = Box(r, r); break;                                   // 7 x 7 cm
            case ShapeKind.Triangle: o = Regular(3, 0.07f / Mathf.Sqrt(3), 90f); break;    // 7 cm sides
            case ShapeKind.Hexagon: o = Regular(6, r, 0f); break;                          // 7 cm corner to corner
            case ShapeKind.Pentagon: o = Regular(5, r, 90f); break;
            case ShapeKind.Octagon: o = Regular(8, r, 22.5f); break;
            case ShapeKind.Rectangle: o = Box(r, r / 2); break;                            // 7 x 3.5 cm
            case ShapeKind.Oval: o = Ellipse(r, 0.0225f); break;                           // 7 x 4.5 cm
            case ShapeKind.Diamond: o = new[] { new Vector2(0.025f, 0), new Vector2(0, r), new Vector2(-0.025f, 0), new Vector2(0, -r) }; break;
            case ShapeKind.Kite: o = new[] { new Vector2(0.03f, 0.012f), new Vector2(0, r), new Vector2(-0.03f, 0.012f), new Vector2(0, -r) }; break;
            case ShapeKind.Trapezoid: o = new[] { new Vector2(r, -0.0225f), new Vector2(r / 2, 0.0225f), new Vector2(-r / 2, 0.0225f), new Vector2(-r, -0.0225f) }; break;
            case ShapeKind.House: o = new[] { new Vector2(0.03f, -r), new Vector2(0.03f, 0.005f), new Vector2(0, r), new Vector2(-0.03f, 0.005f), new Vector2(-0.03f, -r) }; break;
            case ShapeKind.Star: o = Star(5, r, 0.0155f); pp = StarParts(o); break;
            case ShapeKind.FourStar: o = Star(4, r, 0.012f); pp = StarParts(o); break;
            case ShapeKind.Cross:
                const float w = 0.0125f;
                o = new[]
                {
                    new Vector2(r, -w), new Vector2(r, w), new Vector2(w, w), new Vector2(w, r),
                    new Vector2(-w, r), new Vector2(-w, w), new Vector2(-r, w), new Vector2(-r, -w),
                    new Vector2(-w, -w), new Vector2(-w, -r), new Vector2(w, -r), new Vector2(w, -w),
                };
                pp = new List<Vector2[]> { Box(r, w), Box(w, r) };
                break;
            case ShapeKind.Arrow: // pointing +z: a triangle head on a 2.5 cm shaft
                o = new[]
                {
                    new Vector2(0.0125f, -r), new Vector2(0.0125f, 0), new Vector2(r, 0), new Vector2(0, r),
                    new Vector2(-r, 0), new Vector2(-0.0125f, 0), new Vector2(-0.0125f, -r),
                };
                pp = new List<Vector2[]> { new[] { new Vector2(r, 0), new Vector2(0, r), new Vector2(-r, 0) }, Box(0.0125f, r / 2) };
                for (int i = 0; i < 4; i++) pp[1][i].y -= r / 2;
                break;
            case ShapeKind.Heart: o = Heart(out pp); break;
            case ShapeKind.Crescent: o = Crescent(out pp); break;
            case ShapeKind.Arch: o = Arch(out pp); break;
            case ShapeKind.HalfCircle: // 7 cm wide, 3.5 cm deep, flat side at -z
                o = new Vector2[17];
                for (int i = 0; i <= 16; i++)
                {
                    float a = i * Mathf.PI / 16;
                    o[i] = new Vector2(Mathf.Cos(a) * r, Mathf.Sin(a) * r - r / 2);
                }
                break;
            default: throw new System.ArgumentException("No outline for " + k);
        }
        outlines[k] = o;
        parts[k] = pp;
        return o;
    }

    static Vector2 Dir(float a) => new Vector2(Mathf.Cos(a), Mathf.Sin(a));
    static Vector2 Mirror(Vector2 p) => new Vector2(-p.x, p.y);

    static Vector2[] Ellipse(float rx, float rz)
    {
        var o = new Vector2[32];
        for (int i = 0; i < 32; i++) o[i] = Vector2.Scale(Dir(i * Mathf.PI / 16), new Vector2(rx, rz));
        return o;
    }

    // n-point star with a tip at +z: tips at even indices.
    static Vector2[] Star(int n, float outer, float inner)
    {
        var o = new Vector2[2 * n];
        for (int i = 0; i < 2 * n; i++) o[i] = Dir((90f + i * 180f / n) * Mathf.Deg2Rad) * (i % 2 == 0 ? outer : inner);
        return o;
    }

    // The inner polygon plus one triangle per tip.
    static List<Vector2[]> StarParts(Vector2[] o)
    {
        int m = o.Length, n = m / 2;
        var inner = new Vector2[n];
        for (int i = 0; i < n; i++) inner[i] = o[2 * i + 1];
        var list = new List<Vector2[]> { inner };
        for (int i = 0; i < n; i++) list.Add(new[] { o[(2 * i + m - 1) % m], o[2 * i], o[2 * i + 1] });
        return list;
    }

    // Heart, 7 cm wide and 6.5 cm tall, tip at -z: two round lobes joined to the tip by straight sides.
    // Each half (a lobe and the tip) is convex, so those are the collider parts.
    static Vector2[] Heart(out List<Vector2[]> pp)
    {
        const float R = 0.019f, a = 0.016f, b = 0.011f;
        Vector2 c = new Vector2(a, b), tip = new Vector2(0, -0.035f);
        Vector2 d = tip - c;
        float toTip = Mathf.Atan2(d.y, d.x), side = Mathf.Acos(R / d.magnitude);
        float start = toTip + side;                       // where the straight side touches the lobe
        float notch = Mathf.Acos(-a / R);                 // where the lobe reaches the middle at the top
        if (start > notch) start -= 2 * Mathf.PI;

        var right = new List<Vector2>();                  // right edge: tip side up and over the lobe to the notch
        for (int i = 0; i <= 16; i++) right.Add(c + Dir(Mathf.Lerp(start, notch, i / 16f)) * R);
        var o = new List<Vector2> { tip };
        o.AddRange(right);
        for (int i = right.Count - 2; i >= 0; i--) o.Add(Mirror(right[i]));

        var half = new List<Vector2> { tip };             // right half: the lobe's full outer arc and the tip
        float end = start + 2 * Mathf.PI - 2 * side;
        for (int i = 0; i <= 12; i++) half.Add(c + Dir(Mathf.Lerp(start, end, i / 12f)) * R);
        var mirrored = new List<Vector2>();
        for (int i = half.Count - 1; i >= 0; i--) mirrored.Add(Mirror(half[i]));
        pp = new List<Vector2[]> { half.ToArray(), mirrored.ToArray() };
        return o.ToArray();
    }

    // Crescent moon, 7 cm across, opening at +z: a disc with a smaller disc cut out of its top, 1 cm thick at
    // the bottom.
    static Vector2[] Crescent(out List<Vector2[]> pp)
    {
        const float r = 0.035f, m = 0.01f, tipDeg = 40f;
        Vector2 tip = Dir(tipDeg * Mathf.Deg2Rad) * r;
        float cz = (r * r - m * m) / (2 * (tip.y + m)), ri = cz + m; // inner circle through both tips
        var ic = new Vector2(0, cz);
        float a0 = Mathf.Atan2(tip.y - cz, -tip.x), a1 = Mathf.Atan2(tip.y - cz, tip.x) + 2 * Mathf.PI;
        var outer = new List<Vector2>();
        var inner = new List<Vector2>();
        for (int i = 0; i <= 16; i++)
        {
            float t = i / 16f;
            outer.Add(Dir(Mathf.Lerp(180f - tipDeg, 360f + tipDeg, t) * Mathf.Deg2Rad) * r);
            inner.Add(ic + Dir(Mathf.Lerp(a0, a1, t)) * ri);
        }
        return Band(outer, inner, out pp);
    }

    // Arch (bridge block): 7 cm wide, 4.5 cm tall, legs at -z, with a 3.6 cm half-round cut out of the bottom.
    static Vector2[] Arch(out List<Vector2[]> pp)
    {
        const float hw = 0.035f, h = 0.045f, ri = 0.018f;
        var c = new Vector2(0, -h / 2);
        float corner = Mathf.Atan2(h, hw);
        var angles = new List<float> { corner, Mathf.PI - corner };
        for (int i = 0; i <= 16; i++) angles.Add(i * Mathf.PI / 16);
        angles.Sort();
        var outer = new List<Vector2>();
        var inner = new List<Vector2>();
        foreach (var a in angles)
        {
            Vector2 d = Dir(a);
            float t = Mathf.Min(Mathf.Abs(d.x) > 1e-6f ? hw / Mathf.Abs(d.x) : float.MaxValue, d.y > 1e-6f ? h / d.y : float.MaxValue);
            outer.Add(c + d * t);
            inner.Add(c + d * ri);
        }
        return Band(outer, inner, out pp);
    }

    // Outline between two matching counter-clockwise chains (outer, then inner backwards), and the
    // quads between them as convex parts.
    static Vector2[] Band(List<Vector2> outer, List<Vector2> inner, out List<Vector2[]> pp)
    {
        var o = new List<Vector2>(outer);
        for (int i = inner.Count - 1; i >= 0; i--) AddPoint(o, inner[i]);
        if (o.Count > 1 && o[o.Count - 1] == o[0]) o.RemoveAt(o.Count - 1);
        pp = new List<Vector2[]>();
        for (int i = 0; i + 1 < outer.Count; i++)
        {
            var q = new List<Vector2>();
            foreach (var p in new[] { outer[i], outer[i + 1], inner[i + 1], inner[i] }) AddPoint(q, p);
            if (q.Count > 1 && q[q.Count - 1] == q[0]) q.RemoveAt(q.Count - 1);
            if (q.Count >= 3) pp.Add(q.ToArray());
        }
        return o.ToArray();
    }

    static void AddPoint(List<Vector2> list, Vector2 p)
    {
        if (list.Count == 0 || list[list.Count - 1] != p) list.Add(p);
    }

    // Ear clipping: triangles (counter-clockwise index triples) for any simple counter-clockwise polygon,
    // concave ones too. Points may repeat (used for the bridge into a hole).
    public static List<int> Triangulate(IList<Vector2> p)
    {
        var idx = new List<int>();
        for (int i = 0; i < p.Count; i++) idx.Add(i);
        var tris = new List<int>();
        for (int guard = 0; idx.Count > 3 && guard < 10000; guard++)
        {
            bool clipped = false;
            for (int i = 0; i < idx.Count && !clipped; i++)
            {
                int ia = idx[(i + idx.Count - 1) % idx.Count], ib = idx[i], ic = idx[(i + 1) % idx.Count];
                Vector2 a = p[ia], b = p[ib], c = p[ic];
                if (Cross(b - a, c - b) <= 1e-12f) continue; // reflex or flat corner
                bool ear = true;
                foreach (int j in idx)
                {
                    Vector2 q = p[j];
                    if (q == a || q == b || q == c) continue;
                    if (Cross(b - a, q - a) >= 0 && Cross(c - b, q - b) >= 0 && Cross(a - c, q - c) >= 0) { ear = false; break; }
                }
                if (!ear) continue;
                tris.AddRange(new[] { ia, ib, ic });
                idx.RemoveAt(i);
                clipped = true;
            }
            if (!clipped) // only flat leftovers: drop the flattest corner
            {
                int worst = 0;
                float min = float.MaxValue;
                for (int i = 0; i < idx.Count; i++)
                {
                    Vector2 a = p[idx[(i + idx.Count - 1) % idx.Count]], b = p[idx[i]], c = p[idx[(i + 1) % idx.Count]];
                    float x = Mathf.Abs(Cross(b - a, c - b));
                    if (x < min) { min = x; worst = i; }
                }
                idx.RemoveAt(worst);
            }
        }
        if (idx.Count == 3) tris.AddRange(idx);
        return tris;
    }

    static float Cross(Vector2 u, Vector2 v) => u.x * v.y - u.y * v.x;

    static Vector2[] Box(float hx, float hz) => new[] { new Vector2(hx, -hz), new Vector2(hx, hz), new Vector2(-hx, hz), new Vector2(-hx, -hz) };

    static Vector2[] Regular(int n, float r, float startDeg)
    {
        var o = new Vector2[n];
        for (int i = 0; i < n; i++)
        {
            float a = (startDeg + i * 360f / n) * Mathf.Deg2Rad;
            o[i] = new Vector2(Mathf.Cos(a) * r, Mathf.Sin(a) * r);
        }
        return o;
    }

    // Grows the outline outward by d (mitred corners, works for the star's inner corners too).
    public static Vector2[] Offset(Vector2[] o, float d)
    {
        int n = o.Length;
        var res = new Vector2[n];
        for (int i = 0; i < n; i++)
        {
            Vector2 prev = o[(i + n - 1) % n], cur = o[i], next = o[(i + 1) % n];
            Vector2 n0 = EdgeNormal(prev, cur), n1 = EdgeNormal(cur, next);
            Vector2 bis = (n0 + n1).normalized;
            float cos = Mathf.Max(Vector2.Dot(bis, n0), 0.5f); // caps sharp tips at 2x so star/triangle rings stay compact
            res[i] = cur + bis * (d / cos);
        }
        return res;
    }

    static Vector2 EdgeNormal(Vector2 a, Vector2 b)
    {
        var e = b - a;
        return new Vector2(e.y, -e.x).normalized; // outward for a counter-clockwise outline
    }

    public static Rect Bounds(Vector2[] o)
    {
        Vector2 min = o[0], max = o[0];
        foreach (var p in o) { min = Vector2.Min(min, p); max = Vector2.Max(max, p); }
        return Rect.MinMaxRect(min.x, min.y, max.x, max.y);
    }

    static Vector3 V(Vector2 p, float y) => new Vector3(p.x, y, p.y);

    // Upward-facing filled outline at height y.
    public static Mesh Flat(Vector2[] o, float y)
    {
        var verts = new List<Vector3>();
        foreach (var p in o) verts.Add(V(p, y));
        var t = Triangulate(o);
        var tris = new List<int>();
        for (int k = 0; k < t.Count; k += 3) tris.AddRange(new[] { t[k], t[k + 2], t[k + 1] }); // clockwise from above = up
        return Finish("flat", verts, tris, null);
    }

    // Upward-facing band between the outline grown by inner and by outer.
    public static Mesh Ring(Vector2[] o, float inner, float outer, float y)
    {
        Vector2[] a = Offset(o, inner), b = Offset(o, outer);
        int n = o.Length;
        var verts = new List<Vector3>();
        var tris = new List<int>();
        for (int i = 0; i < n; i++) { verts.Add(V(a[i], y)); verts.Add(V(b[i], y)); }
        for (int i = 0; i < n; i++)
        {
            int j = (i + 1) % n;
            int ai = 2 * i, bi = 2 * i + 1, aj = 2 * j, bj = 2 * j + 1;
            tris.AddRange(new[] { ai, aj, bj, ai, bj, bi });
        }
        return Finish("ring", verts, tris, null);
    }

    // Closed prism of height h centred on the origin (extruded along y).
    public static Mesh Prism(Vector2[] o, float h, bool smoothSides)
    {
        int n = o.Length;
        float y0 = -h / 2, y1 = h / 2;
        var verts = new List<Vector3>();
        var normals = new List<Vector3>();
        var tris = new List<int>();

        // Caps.
        var t = Triangulate(o);
        foreach (var (y, up) in new[] { (y1, true), (y0, false) })
        {
            int c = verts.Count;
            foreach (var p in o) { verts.Add(V(p, y)); normals.Add(up ? Vector3.up : Vector3.down); }
            for (int k = 0; k < t.Count; k += 3)
            {
                if (up) tris.AddRange(new[] { c + t[k], c + t[k + 2], c + t[k + 1] });
                else tris.AddRange(new[] { c + t[k], c + t[k + 1], c + t[k + 2] });
            }
        }

        // Sides.
        for (int i = 0; i < n; i++)
        {
            Vector2 p = o[i], q = o[(i + 1) % n];
            Vector3 nf = V(EdgeNormal(p, q), 0);
            Vector3 np = nf, nq = nf;
            if (smoothSides) // round shapes: average the normals of neighbouring sides
            {
                np = V((EdgeNormal(o[(i + n - 1) % n], p) + EdgeNormal(p, q)).normalized, 0);
                nq = V((EdgeNormal(p, q) + EdgeNormal(q, o[(i + 2) % n])).normalized, 0);
            }
            int s = verts.Count;
            verts.Add(V(p, y0)); verts.Add(V(q, y0)); verts.Add(V(q, y1)); verts.Add(V(p, y1));
            normals.Add(np); normals.Add(nq); normals.Add(nq); normals.Add(np);
            tris.AddRange(new[] { s, s + 3, s + 2, s, s + 2, s + 1 });
        }
        return Finish("prism", verts, tris, normals);
    }

    // A square lid tile (side 2 * half) at y = 0 with the hole cut out, plus the pocket walls going down to -depth
    // (facing into the hole). Works for any hole outline: the tile top is one polygon, the square joined to the
    // hole by a cut from the hole's rightmost point, triangulated by ear clipping.
    public static Mesh HoleTile(Vector2[] hole, float half, float depth)
    {
        int n = hole.Length, m = 0;
        for (int i = 1; i < n; i++) if (hole[i].x > hole[m].x) m = i;
        var bridge = new Vector2(half, hole[m].y);
        var poly = new List<Vector2>
        {
            bridge, new Vector2(half, half), new Vector2(-half, half), new Vector2(-half, -half), new Vector2(half, -half), bridge,
        };
        for (int i = 0; i <= n; i++) poly.Add(hole[((m - i) % n + n) % n]); // the hole, clockwise, back to its start

        var verts = new List<Vector3>();
        var tris = new List<int>();
        foreach (var p in poly) verts.Add(V(p, 0));
        var t = Triangulate(poly);
        for (int k = 0; k < t.Count; k += 3) tris.AddRange(new[] { t[k], t[k + 2], t[k + 1] }); // facing up

        for (int i = 0; i < n; i++) // pocket wall under each hole edge, facing into the hole
        {
            Vector2 a = hole[i], b = hole[(i + 1) % n];
            int s = verts.Count;
            verts.Add(V(a, -depth)); verts.Add(V(b, -depth)); verts.Add(V(b, 0)); verts.Add(V(a, 0));
            tris.AddRange(new[] { s, s + 2, s + 3, s, s + 1, s + 2 });
        }
        return Finish("tile", verts, tris, null);
    }

    static Mesh Finish(string name, List<Vector3> verts, List<int> tris, List<Vector3> normals)
    {
        var m = new Mesh { name = name };
        m.SetVertices(verts);
        m.SetTriangles(tris, 0);
        if (normals != null) m.SetNormals(normals);
        else m.RecalculateNormals();
        m.RecalculateBounds();
        return m;
    }
}
