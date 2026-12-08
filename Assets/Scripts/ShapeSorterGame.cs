using System;
using System.Collections;
using System.Collections.Generic;
using UnityEngine;
using UnityEngine.Events;
using TMPro;
using Random = UnityEngine.Random;
#if UNITY_EDITOR
using UnityEditor;
using UnityEditor.SceneManagement;
#endif
#if UNITY_6000_0_OR_NEWER
using PhysicMat = UnityEngine.PhysicsMaterial;
using PhysicMaterialCombine = UnityEngine.PhysicsMaterialCombine;
#else
using PhysicMat = UnityEngine.PhysicMaterial;
#endif

// Shape-sorter game. Add this component by hand to the game surface (the table's leather "Play Area",
// which has a BoxCollider). As soon as it is added it builds, IN THE EDITOR (saved in the scene):
//   - the box carpet (violet), 2.5 cm bigger on every side than the biggest box (5 columns),
//   - the two pieces carpets (red) left and right of it, 1 cm away; the shapes are placed on these,
//   - the box, `columns` wide, with a closed lid,
//   - the buttons in the Buttons list, in a row in front of the box carpet (-Z side), 3 x 2 cm, each with its name
//     written on the surface; poking one (Meta Interaction SDK) runs its On Pressed,
//   - a blank sheet of paper in front of the buttons; displays (a clock, text...) go on it as children of its
//     "Paper" object (the Paper property), which is unscaled and sits on the paper's top.
// Everything goes under a "Layout" child of the surface, so it moves with the table. Changing a setting rebuilds it;
// right-click > "Rebuild Layout" rebuilds by hand (e.g. after resizing the surface).
// On Play it puts all 20 shapes on the pieces carpets. Building blocks (public, for buttons or other scripts):
//   - EmptyBox(): removes the holes, the lid is a plain slab again,
//   - SetColumns(n): box size, 2..5 columns; rebuilds the box closed,
//   - GenerateHoles(): 2 x columns holes in the lid, each a different shape picked at random (no repeats),
//   - GeneratePieces(): new shapes on the pieces carpets: with holes one per hole plus half as many again of other
//     shapes (2x5 board: 15, 2x2: 6), all different; with an empty box all 20. Random colours.
// ShapeSorterRound (same object) puts them together: StartGame, StopGame (clock) and MainMenu.
//
// Detection (every physics step), the same whether a shape is placed gently, dropped, falls in on its own or is
// pushed in:
//   - the holes are real: each lid tile has a cut-out 5 mm wider than its shape all round and a pocket below it;
//   - each hole has one hole volume: the hole's shape, from the pocket floor up to 2.5 cm above the
//     entrance;
//   1. shape check (also while held): of the holes whose band the shape is in, it is on the one holding most of its
//      volume; wrong shape = red (nothing else measured), right shape = orange (area check on that hole only),
//      no hole = white;
//   2. on letting go: right shape with area >= `area` snaps into the hole (0.15 s), then physics;
//   3. volume check, only after that snap: resting and all of it inside the hole volume = green. Green is not
//      checked any more until the shape is grabbed, then it starts again at 1.
//   - area: for each face pair (cube: any of its 3 axes, rectangle: up/down and ends, others: top/bottom) whose axis
//     is within `axisAngle` (25 deg) of vertical and turned within `axisAngle` of a way it fits, the faces of the pair
//     that are in the band are projected straight down onto the hole; score = the worse of them, each = share of the
//     face over the opening (all of it over = 100%).
// Shapes off the board for 15 s go back to a free spot on a mat.
// "Show Debug" draws the hole volumes as blue wire outlines, and dots for the projected face points
// (green = over the hole, red = not).
public class ShapeSorterGame : MonoBehaviour
{
    [Range(2, 5)] public int columns = 5;   // grid is 2 rows x this many columns
    [Tooltip("Area check: how well the shape's two faces line up with the hole opening before it is dropped into the hole.")]
    [Range(0.5f, 1f)] public float area = 0.9f;
    [Tooltip("Area check only for a face pair whose axis is tilted at most this far from vertical, and turned at most this far from a way it fits the hole.")]
    [Range(0f, 90f)] public float axisAngle = 25f;
    public bool showDebug;

    [Header("Layout (built in the editor)")]
    [Tooltip("Gap between the box carpet and each pieces carpet.")]
    public float piecesCarpetGap = 0.01f;
    [Tooltip("Gap between the box carpet's front (-Z) edge and the buttons.")]
    public float buttonDistance = 0.02f;
    [Tooltip("Gap between two buttons, edge to edge.")]
    public float buttonGap = 0.09f;
    [Tooltip("Width x depth of the paper in front of the buttons.")]
    public Vector2 paperSize = new Vector2(0.24f, 0.07f);
    [Tooltip("Gap between the buttons' name labels and the paper.")]
    public float paperDistance = 0.01f;
    public List<GameButton> buttons = new List<GameButton>();

    [Serializable]
    public class GameButton
    {
        [Tooltip("Written on the surface in front of the button.")]
        public string name;
        [Tooltip("What the button does: drag an object in and pick a function, like a UI Button's OnClick.")]
        public UnityEvent onPressed = new UnityEvent();
    }

    // Made in the editor and saved in the scene.
    [SerializeField, HideInInspector] Transform layout;   // carpets, box and buttons (same frame as the box)
    [SerializeField, HideInInspector] Transform box;
    [SerializeField, HideInInspector] GameObject lid;     // slab filling the lid's frame; replaced by the hole tiles
    [SerializeField, HideInInspector] int boxColumns;
    [SerializeField, HideInInspector] Transform paper;
    [SerializeField, HideInInspector] TextMeshPro display;
    [SerializeField, HideInInspector] string builtFor;

    const float Size = 0.07f;                       // every shape fits 7 cm
    const float SnapDuration = 0.15f;
    const float Band = 0.025f;                      // the hole volume reaches 2.5 cm above the entrance
    const float Spacing = 0.12f;                    // hole to hole
    const float LidTop = 0.12f;                     // box height
    const float Protrude = 0.015f;                  // a fitted shape sticks out 1.5 cm
    const float PocketDepth = Size - Protrude;      // so a shape in a hole rests on the pocket floor
    const float Clearance = 0.005f;                 // hole is 5 mm wider than its shape all round
    const float MatW = 0.27f, MatD = 0.36f;          // pieces carpets: 3 x 4 spots, 9 cm apart
    const float BoxCarpetT = 0.004f, MatT = 0.006f;  // carpet thickness; the box stands on its carpet
    const float BoxCarpetMargin = 0.025f;            // box carpet: 2.5 cm past the biggest box (5 columns) all round
    static readonly Color BoxCarpetColor = new Color(0.36f, 0.12f, 0.55f), PiecesCarpetColor = new Color(0.55f, 0.04f, 0.06f);
    const float LidT = 0.02f, Inset = 0.01f;         // lid thickness; the body is 1 cm inside the lid's edge
    const float PaperT = 0.001f;
    const float LabelGap = 0.007f, LabelH = 0.016f;   // button name: gap from the button, height
    const float ButtonW = 0.03f, ButtonD = 0.02f, ButtonBaseT = 0.004f, ButtonCapT = 0.008f;
    const float RespawnAfter = 15f;
    const int Grid = 10;                            // face sample grid (Grid x Grid, points outside the face dropped)

    public class Hole
    {
        public ShapeKind kind;
        public Transform t;               // on the lid surface at the hole centre, up = out of the box
        public Vector2[] outline;
        public Renderer ring;
        public ShapeSorterPiece fitted;
        public Vector2[] cut;             // the real hole outline (shape + clearance)
        public GameObject band;           // debug wire of the hole volume
        public TextMeshPro label;         // debug: everything measured on this hole this step
        public float dS, dV, dA, dR, dT; // debug this step: selection volume, snap volume, area, rotation, tilt (-1 = not calculated)
        public Bounds bandBounds;         // world box around the hole volume (pocket floor to band), quick test
    }


    enum Lamp { White, Red, Orange, Green }

    readonly List<Hole> holes = new List<Hole>();
    readonly List<ShapeSorterPiece> pieces = new List<ShapeSorterPiece>();
    readonly List<Vector3> spawnSpots = new List<Vector3>(); // 12 per pieces carpet, local to the layout
    readonly List<Transform> debugDots = new List<Transform>();
    int dotsUsed;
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
        if (layout == null || box == null) BuildLayout(); // not built in the editor: build it now
        else if (boxColumns != Mathf.Clamp(columns, 2, 5)) BuildBoxBody();
        GeneratePieces(); // main menu: closed box, all 20 shapes on the carpets
    }

    // 12 spots per pieces carpet, local to the layout.
    void FindSpawnSpots()
    {
        spawnSpots.Clear();
        float cx = CarpetHalf.x + piecesCarpetGap + MatW / 2;
        foreach (var side in new[] { -1f, 1f })
            for (int i = 0; i < 3; i++)      // 9 cm apart, shapes turned in right angles: they never overlap
                for (int j = 0; j < 4; j++)
                    spawnSpots.Add(new Vector3(side * cx + (i - 1) * MatW / 3, MatT, (j - 1.5f) * MatD / 4));
    }

    // Half size (x, z) of the box's lid for this many columns (2 rows).
    static Vector2 BoxHalf(int cols) => new Vector2(cols * Spacing / 2 + 0.015f, 2 * Spacing / 2 + 0.02f);
    Vector2 CarpetHalf => BoxHalf(5) + Vector2.one * BoxCarpetMargin;

    // Columns of the box that is built (2 rows).
    public int BoxColumns => boxColumns;

    // Sets the box size (columns, 2..5) and rebuilds the box closed (no holes). Shapes stay where they are.
    public void SetColumns(int n)
    {
        columns = Mathf.Clamp(n, 2, 5);
        if (box == null || boxColumns == columns) return;
        EmptyBox();
        BuildBoxBody();
    }

    // Closes the box: removes the holes and fills the lid's frame with the plain slab. Shapes stay where they are.
    [ContextMenu("Empty Box")]
    public void EmptyBox()
    {
        foreach (var p in pieces) if (p != null) { p.fitted = null; p.snapTime = -1f; p.inside = false; }
        foreach (var h in holes) if (h.t != null) Kill(h.t.gameObject);
        holes.Clear();
        allFittedSent = false;
        if (lid == null) CloseLid();
    }

    // Raised once when every hole has its shape in it (all green).
    public event Action AllFitted;
    bool allFittedSent;

    // Text on the paper (the size in the main menu; ShapeSorterRound shows its clock here).
    public TextMeshPro Display => display;

    // Cuts 2 x columns new holes into the lid, one shape kind each (random every time). Shapes in the old holes are
    // let go; call GeneratePieces() after it for the round's shapes.
    [ContextMenu("Generate Holes")]
    public void GenerateHoles()
    {
        EmptyBox();
        if (boxColumns != Mathf.Clamp(columns, 2, 5)) BuildBoxBody(); // columns changed in Play mode
        if (lid != null) { Kill(lid); lid = null; } // the hole tiles fill the frame instead
        if (slippery == null) slippery = Slippery();
        var lidWood = Mat(LidWood);
        int cols = boxColumns, rows = 2;

        // Unique shape per hole.
        var kinds = new List<ShapeKind>((ShapeKind[])System.Enum.GetValues(typeof(ShapeKind)));
        Shuffle(kinds);

        var holeMat = Mat(new Color(0.2f, 0.1f, 0.05f)); // pocket floor: dark wood, not black
        for (int i = 0; i < rows * cols; i++)
        {
            int c = i % cols, r = i / cols;
            var h = new Hole { kind = kinds[i], outline = ShapeSorterMeshes.Outline(kinds[i]) };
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
            BandBounds(h);
            h.band = new GameObject("Debug Hole Volume");
            h.band.transform.SetParent(h.t, false);
            WirePrism(h.band.transform, cut, -PocketDepth, Band, debugBand);
            h.band.SetActive(false);
            h.label = Label(h.t, Vector3.up * 0.06f);
            holes.Add(h);
        }
    }

    // Deletes all shapes (also the ones in holes) and puts new ones on the pieces carpets, random colours:
    //   - box with holes: one per hole plus 50% extra shapes with no hole (rounded up, all different),
    //   - empty box: all 20 shapes.
    [ContextMenu("Generate Pieces")]
    public void GeneratePieces()
    {
        ClearPieces();
        if (holes.Count == 0)
        {
            foreach (ShapeKind k in Enum.GetValues(typeof(ShapeKind))) pieces.Add(CreatePiece(k));
            return;
        }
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
        foreach (var p in pieces) if (p != null) Kill(p.gameObject);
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
        if (spawnSpots.Count == 0) FindSpawnSpots();
        var free = new List<Vector3>();
        foreach (var s in spawnSpots)
        {
            Vector3 w = layout.TransformPoint(s);
            bool taken = false;
            foreach (var other in pieces)
                if (other != null && other != piece && Vector3.Distance(other.transform.position, w) < 0.06f) { taken = true; break; }
            if (!taken) free.Add(w);
        }
        bool found = free.Count > 0;
        Vector3 spot = found ? free[Random.Range(0, free.Count)] : layout.TransformPoint(spawnSpots[Random.Range(0, spawnSpots.Count)]);
        Vector3 pos = spot + layout.up * (Size / 2 + (found ? 0.005f : 0.15f)); // all full: drop on top
        Quaternion rot = Quaternion.AngleAxis(Random.Range(0, 4) * 90f, layout.up) * layout.rotation; // right angles: fits a 9 cm spot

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
        if (showDebug) foreach (var h in holes) h.dS = h.dV = h.dA = h.dR = h.dT = -1f;
        dotsUsed = 0;

        var lights = new Lamp[holes.Count];
        foreach (var p in pieces)
        {
            if (p == null) continue;
            bool held = p.IsHeld;

            if (p.fitted != null && held) { p.fitted.fitted = null; p.fitted = null; p.snapTime = -1f; p.inside = false; } // grabbed out
            if (p.fitted != null)
            {
                StepSnap(p);
                // Volume check after the snap, until all of it is inside = green; then nothing more until grabbed.
                if (p.snapTime < 0f && !p.inside)
                {
                    float v = VolumeScore(p, p.fitted);
                    p.inside = v >= 1f;
                    if (showDebug) p.fitted.dV = v;
                }
                continue;
            }

            // 1. Which hole is the shape on (most volume, only holes whose band it is in)? 2. Right shape? (no: red)
            // 3. Right shape: area check on that hole: orange; not held with area >= `area`: snap.
            int i = Locate(p);
            if (i >= 0)
            {
                var h = holes[i];
                Lamp l = Lamp.Red;
                if (p.kind == h.kind)
                {
                    float a = FaceOverlap(p, h);
                    l = Lamp.Orange;
                    bool snap = h.fitted == null && !held && a >= area;
                    if (showDebug) h.dA = a;
                    if (snap) StartSnap(p, h);
                }

                if (h.fitted == null && l > lights[i]) lights[i] = l;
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
            var f = holes[i].fitted;
            var l = f != null ? (f.inside ? Lamp.Green : Lamp.Orange) : lights[i];
            var m = l == Lamp.Green ? green : l == Lamp.Orange ? orange : l == Lamp.Red ? red : white;
            if (holes[i].ring.sharedMaterial != m) holes[i].ring.sharedMaterial = m;
            if (holes[i].band.activeSelf != showDebug) holes[i].band.SetActive(showDebug);
            if (holes[i].label != null)
            {
                holes[i].label.gameObject.SetActive(showDebug);
                var h = holes[i];
                if (showDebug) h.label.text = $"s {Num(h.dS, "%")}\nv {Num(h.dV, "%")}\na {Num(h.dA, "%")}\nr {Num(h.dR, "°")}\nt {Num(h.dT, "°")}";
            }
        }
        for (int i = dotsUsed; i < debugDots.Count; i++)
            if (debugDots[i].gameObject.activeSelf) debugDots[i].gameObject.SetActive(false);

        if (!allFittedSent && holes.Count > 0 && holes.TrueForAll(x => x.fitted != null && x.fitted.inside))
        {
            allFittedSent = true;
            AllFitted?.Invoke();
        }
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

    // The hole this shape is on, or -1: of the holes whose band it is in (quick box test first, so only those holes
    // are measured), the one holding most of the shape's volume.
    int Locate(ShapeSorterPiece p)
    {
        int best = -1;
        float most = 0f;
        var shapeBounds = p.Rend.bounds;
        for (int i = 0; i < holes.Count; i++)
        {
            if (!shapeBounds.Intersects(holes[i].bandBounds)) continue; // not in this hole's band: not measured
            float v = VolumeScore(p, holes[i]);
            if (v > most) { most = v; best = i; }
        }
        if (showDebug && best >= 0) holes[best].dS = most;
        return best;
    }

    // Area check: for each face pair of the shape whose axis is within `axisAngle` of vertical and turned within
    // `axisAngle` of a way it fits the hole, project the pair's faces that are in the band straight down onto the hole;
    // score = the worse of them, each = share of the face over the opening (all of it over = 100%).
    // Returns the best pair's score (0 if none).
    float FaceOverlap(ShapeSorterPiece p, Hole h)
    {
        float best = 0f;
        Vector3 up = h.t.up;
        Matrix4x4 toHole = h.t.worldToLocalMatrix * p.transform.localToWorldMatrix; // shape local -> hole local
        foreach (var face in Faces(p.kind))
        {
            Vector3 axis = p.transform.TransformDirection(face.axis);
            float tilt = Mathf.Min(Vector3.Angle(axis, up), Vector3.Angle(-axis, up));
            bool flattest = showDebug && (h.dT < 0f || tilt < h.dT); // debug shows the axis closest to vertical
            if (flattest) { h.dT = tilt; h.dR = -1f; }
            if (tilt > axisAngle) continue;
            float turn = TurnAngle(p, h, face.axis);
            if (flattest) h.dR = turn;
            if (turn > axisAngle) continue;
            float score = 1f;
            bool any = false;
            foreach (var sign in new[] { -1f, 1f })
            {
                Vector3 l = toHole.MultiplyPoint3x4(face.axis * sign * (Size / 2)); // face centre
                if (l.y < -PocketDepth - 0.005f || l.y > Band || new Vector2(l.x, l.z).sqrMagnitude > Size * Size) continue;
                any = true;
                float f = FaceScore(toHole, face, sign, h);
                score = Mathf.Min(score, f);
            }
            if (any) best = Mathf.Max(best, score);
        }
        return best;
    }

    // How far the shape is turned (around the face pair's axis) from the nearest way it fits the hole with that axis
    // up, in degrees (180 if it can't fit with that axis up). Stops early once it is within `axisAngle`, unless debug.
    float TurnAngle(ShapeSorterPiece p, Hole h, Vector3 localAxis)
    {
        Vector3 up = h.t.up;
        Vector3 r = Vector3.Cross(localAxis, Mathf.Abs(localAxis.y) > 0.9f ? Vector3.right : Vector3.up).normalized;
        Vector3 mine = Vector3.ProjectOnPlane(p.transform.rotation * r, up);
        float min = 180f;
        foreach (var q in FitRotations(p.kind))
        {
            Quaternion c = h.t.rotation * q;
            if (Mathf.Abs(Vector3.Dot(c * localAxis, up)) < 0.99f) continue; // fits with another axis up
            min = Mathf.Min(min, Vector3.Angle(mine, Vector3.ProjectOnPlane(c * r, up)));
            if (min <= axisAngle && !showDebug) break;
        }
        return min;
    }

    // Debug number: % rounded down ("90%" means 90% or more), degrees rounded; "-" if not calculated this step.
    static string Num(float v, string unit) =>
        v < 0f ? "-" : unit == "%" ? Mathf.FloorToInt(v * 100f) + "%" : Mathf.RoundToInt(v) + unit;

    // Show Debug on / off (for a button).
    [ContextMenu("Toggle Debug")]
    public void ToggleDebug() => showDebug = !showDebug;

    // Share of the face's sample points that lie over the hole opening, projected straight down.
    float FaceScore(Matrix4x4 toHole, Face face, float sign, Hole h)
    {
        Vector3 offset = face.axis * sign * (Size / 2);
        int over = 0;
        foreach (var pt in face.points)
        {
            Vector3 l = toHole.MultiplyPoint3x4(pt + offset);
            bool hit = Inside(h.cut, new Vector2(l.x, l.z));
            if (hit) over++;
            if (showDebug) Dot(h.t.TransformPoint(new Vector3(l.x, 0.003f, l.z)), hit);
        }
        return (float)over / face.points.Length;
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

    // Share of the shape's volume inside the hole volume (the cut-out outline from the pocket floor up to 2.5 cm).
    // A shape sitting down in its hole scores about 100%; one resting on the lid at most band / 7 cm.
    float VolumeScore(ShapeSorterPiece p, Hole h)
    {
        var pts = VolumePoints(p.kind);
        int inside = 0;
        foreach (var pt in pts)
        {
            Vector3 l = h.t.InverseTransformPoint(p.transform.TransformPoint(pt));
            if (l.y >= -PocketDepth - 0.005f && l.y <= Band && Inside(h.cut, new Vector2(l.x, l.z))) inside++;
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

    // World box around the hole volume: the cut-out, from the pocket floor up to 2.5 cm above the entrance.
    void BandBounds(Hole h)
    {
        var b = new Bounds(h.t.TransformPoint(new Vector3(h.cut[0].x, Band, h.cut[0].y)), Vector3.zero);
        foreach (var c in h.cut)
            foreach (var y in new[] { -PocketDepth, Band })
                b.Encapsulate(h.t.TransformPoint(new Vector3(c.x, y, c.y)));
        h.bandBounds = b;
    }

    // ------------------------------------------------------------------ snap

    // Let go with enough area: moves the shape into the hole (0.15 s), turned to the nearest way it fits. Then
    // physics takes over and the volume check decides green.
    void StartSnap(ShapeSorterPiece p, Hole h)
    {
        h.fitted = p;
        p.fitted = h;
        p.inside = false;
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
        rb.isKinematic = true;
        rb.MovePosition(Vector3.Lerp(p.snapFromPos, p.snapToPos, k));
        rb.MoveRotation(Quaternion.Slerp(p.snapFromRot, p.snapToRot, k));
        if (k >= 1f) { p.snapTime = -1f; rb.isKinematic = false; } // now it just rests in its pocket
    }

    // Every rotation (relative to the hole) in which the shape fits it.
    static readonly Dictionary<ShapeKind, List<Quaternion>> fitRotations = new Dictionary<ShapeKind, List<Quaternion>>();

    static List<Quaternion> FitRotations(ShapeKind k)
    {
        if (fitRotations.TryGetValue(k, out var cached)) return cached;
        var list = new List<Quaternion>();
        fitRotations[k] = list;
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
    static TextMeshPro Label(Transform parent, Vector3 localPos)
    {
        var go = new GameObject("Debug Info");
        go.transform.SetParent(parent, false);
        var t = go.AddComponent<TextMeshPro>(); // works in VR builds (single pass); turns the Transform into a RectTransform
        go.transform.localPosition = localPos;
        t.rectTransform.sizeDelta = new Vector2(0.24f, 0.16f);
        t.alignment = TextAlignmentOptions.Bottom;
        t.enableAutoSizing = true;
        t.fontSizeMin = 0.01f;
        t.fontSizeMax = 0.12f;
        t.color = Color.white;
        t.outlineWidth = 0.2f;
        t.outlineColor = Color.black;
        // Drawn on top of everything (no depth test), so it shows through the box and the shapes.
        var mat = new Material(t.fontSharedMaterial);
        var overlay = Shader.Find("TextMeshPro/Distance Field Overlay");
        if (overlay != null) mat.shader = overlay;
        mat.SetFloat("unity_GUIZTestMode", (float)UnityEngine.Rendering.CompareFunction.Always);
        mat.renderQueue = 4000;
        t.fontSharedMaterial = mat;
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

    // ------------------------------------------------------------------ layout (built in the editor)

    static readonly Color Wood = new Color(0.25f, 0.13f, 0.07f), LidWood = new Color(0.42f, 0.16f, 0.09f);

    // Carpets, the closed box and the buttons, under a "Layout" child of this surface at the centre of its top face.
    // Rebuilds everything.
    void BuildLayout()
    {
        if (layout != null) Kill(layout.gameObject);
        var r = GetComponent<Renderer>();
        template = r != null ? r.sharedMaterial : null;
        slippery = Slippery();

        // Child of this surface, on its top face. The surface is scaled flat (e.g. 1.38 x 0.01 x 0.63), so the holder
        // gets the inverse scale: everything under it is back to normal size and never squashed.
        layout = new GameObject("Layout").transform;
        layout.SetParent(transform, false);
        var b = LocalBounds();
        layout.localPosition = b.center + Vector3.up * b.extents.y;
        layout.localRotation = Quaternion.identity;
        var sc = transform.localScale;
        layout.localScale = new Vector3(1f / sc.x, 1f / sc.y, 1f / sc.z);

        var ch = CarpetHalf;
        Part("Box Carpet", layout, new Vector3(0, BoxCarpetT / 2, 0), new Vector3(ch.x * 2, BoxCarpetT, ch.y * 2), Mat(BoxCarpetColor));
        var mat = Mat(PiecesCarpetColor);
        foreach (var side in new[] { -1f, 1f })
            Part("Pieces Carpet", layout, new Vector3(side * (ch.x + piecesCarpetGap + MatW / 2), MatT / 2, 0), new Vector3(MatW, MatT, MatD), mat);

        box = new GameObject("Shape Sorter").transform;
        box.SetParent(layout, false);
        box.localPosition = Vector3.up * BoxCarpetT; // stands on its carpet
        BuildBoxBody();

        var baseMat = Mat(new Color(0.55f, 0.42f, 0.18f)); // brass
        var capMat = Mat(new Color(0.6f, 0.08f, 0.06f));   // red enamel
        bool pokeOk = true;
        float z = -(ch.y + buttonDistance + ButtonD / 2);
        for (int i = 0; i < buttons.Count; i++)
        {
            float x = (i - (buttons.Count - 1) / 2f) * (ButtonW + buttonGap);
            pokeOk &= BuildButton(i, new Vector3(x, 0, z), baseMat, capMat);
        }
        if (!pokeOk) Debug.LogWarning("[ShapeSorter] Meta Interaction SDK not found (or changed): the buttons can't be poked.");

        // Blank paper in front of the buttons (further toward -Z). Things (a clock, text...) go on it as children of
        // Paper: its origin is the middle of the paper's top, unscaled, x = width, z = depth, -Z edge toward the player.
        float paperZ = z - (ButtonD / 2 + LabelGap + LabelH) - paperDistance - paperSize.y / 2;
        paper = new GameObject("Paper").transform;
        paper.SetParent(layout, false);
        paper.localPosition = new Vector3(0, PaperT, paperZ);
        Part("Sheet", paper, new Vector3(0, -PaperT / 2, 0), new Vector3(paperSize.x, PaperT, paperSize.y), Mat(new Color(0.93f, 0.89f, 0.78f)), false);

        // Text on the paper: the box size in the main menu, the clock during a round.
        var dgo = new GameObject("Display");
        dgo.transform.SetParent(paper, false);
        display = dgo.AddComponent<TextMeshPro>(); // turns the Transform into a RectTransform, so place it after
        dgo.transform.localPosition = new Vector3(0, 0.0005f, 0);
        dgo.transform.localRotation = Quaternion.Euler(90, 0, 0); // flat, readable from the -Z side
        display.rectTransform.sizeDelta = paperSize - Vector2.one * 0.01f; // 5 mm margin
        display.alignment = TextAlignmentOptions.Center;
        display.enableAutoSizing = true;
        display.fontSizeMin = 0.01f;
        display.fontSizeMax = 0.5f;
        display.color = new Color(0.12f, 0.08f, 0.05f);
        display.text = "2 X " + boxColumns;
#if UNITY_6000_0_OR_NEWER
        display.textWrappingMode = TextWrappingModes.NoWrap;
#else
        display.enableWordWrapping = false;
#endif
    }

    // The paper in front of the buttons: put displays on it as children (see BuildLayout). Its size is paperSize.
    public Transform Paper => paper;

    // Box, same look as before: a walnut body (1 cm inset) under a 2 cm mahogany lid that overhangs it.
    // Built from parts that only touch, never overlap: a solid base up to the pocket floors, thin walls up to the
    // lid, the lid's frame (always there) and, inside it, either one plain slab (closed) or one tile per hole with a
    // real cut-out and pocket walls (GenerateHoles). Everything is closed, so nothing gets stuck inside.
    void BuildBoxBody()
    {
        for (int i = box.childCount - 1; i >= 0; i--) Kill(box.GetChild(i).gameObject);
        holes.Clear();
        debugDots.Clear();
        if (slippery == null) slippery = Slippery();

        int cols = Mathf.Clamp(columns, 2, 5), rows = 2;
        boxColumns = cols;
        var half = BoxHalf(cols);
        var wood = Mat(Wood);
        float floorY = LidTop - PocketDepth, wallTop = LidTop - LidT;
        float gx = cols * Spacing / 2, gz = rows * Spacing / 2; // tile grid
        float bx = half.x - Inset, bz = half.y - Inset;         // body
        Block("Base", -bx, bx, 0f, floorY, -bz, bz, wood);
        foreach (var sx in new[] { -1f, 1f })
            Block("Wall", Mathf.Min(sx * gx, sx * bx), Mathf.Max(sx * gx, sx * bx), floorY, wallTop, -bz, bz, wood);
        foreach (var sz in new[] { -1f, 1f })
            Block("Wall", -gx, gx, floorY, wallTop, Mathf.Min(sz * gz, sz * bz), Mathf.Max(sz * gz, sz * bz), wood);
        var lidWood = Mat(LidWood);
        foreach (var sx in new[] { -1f, 1f })
            Block("Lid Frame", Mathf.Min(sx * gx, sx * half.x), Mathf.Max(sx * gx, sx * half.x), wallTop, LidTop, -half.y, half.y, lidWood);
        foreach (var sz in new[] { -1f, 1f })
            Block("Lid Frame", -gx, gx, wallTop, LidTop, Mathf.Min(sz * gz, sz * half.y), Mathf.Max(sz * gz, sz * half.y), lidWood);
        CloseLid();
    }

    // Fills the lid's frame with one plain slab (no holes).
    void CloseLid()
    {
        if (slippery == null) slippery = Slippery();
        float gx = boxColumns * Spacing / 2, gz = Spacing; // tile grid (2 rows)
        lid = Block("Lid", -gx, gx, LidTop - LidT, LidTop, -gz, gz, Mat(LidWood));
    }

    // One button: brass base, red cap, poke surface on the cap's top, name on the surface in front (toward -Z).
    bool BuildButton(int i, Vector3 pos, Material baseMat, Material capMat)
    {
        var b = buttons[i];
        var go = new GameObject("Button " + (i + 1) + " (" + b.name + ")");
        go.transform.SetParent(layout, false);
        go.transform.localPosition = pos;

        Part("Base", go.transform, new Vector3(0, ButtonBaseT / 2, 0), new Vector3(ButtonW + 0.006f, ButtonBaseT, ButtonD + 0.006f), baseMat);
        var cap = Part("Cap", go.transform, new Vector3(0, ButtonBaseT + ButtonCapT / 2, 0), new Vector3(ButtonW, ButtonCapT, ButtonD), capMat, false);

        var tb = go.AddComponent<TableButton>();
        tb.owner = this;
        tb.index = i;
        tb.cap = cap.transform;

        // Name, lying flat on the surface in front of the button, readable from the -Z side.
        var label = new GameObject("Label");
        label.transform.SetParent(go.transform, false);
        var tmp = label.AddComponent<TextMeshPro>(); // turns the Transform into a RectTransform, so place it after
        const float labelH = LabelH;
        label.transform.localPosition = new Vector3(0, 0.0008f, -(ButtonD / 2 + LabelGap + labelH / 2));
        label.transform.localRotation = Quaternion.Euler(90, 0, 0);
        tmp.rectTransform.sizeDelta = new Vector2(Mathf.Max((ButtonW + buttonGap) - 0.01f, ButtonW * 2), labelH);
        tmp.text = b.name;
        tmp.alignment = TextAlignmentOptions.Center;
        tmp.enableAutoSizing = true;
        tmp.fontSizeMin = 0.01f;
        tmp.fontSizeMax = 0.14f;
        tmp.color = new Color(0.95f, 0.85f, 0.55f);
#if UNITY_6000_0_OR_NEWER
        tmp.textWrappingMode = TextWrappingModes.NoWrap;
#else
        tmp.enableWordWrapping = false;
#endif

        // Poke surface at the top of the cap; its normal (blue arrow) points up, toward the finger.
        var surface = new GameObject("Poke Surface");
        surface.transform.SetParent(go.transform, false);
        surface.transform.localPosition = new Vector3(0, ButtonBaseT + ButtonCapT, 0);
        surface.transform.localRotation = Quaternion.LookRotation(Vector3.up, Vector3.forward);
        return AddPoke(go, surface);
    }

    // Called by the buttons.
    public void PressButton(int i)
    {
        if (i >= 0 && i < buttons.Count) buttons[i].onPressed.Invoke();
    }

    // Same parts as Interaction SDK's poke button: PlaneSurface + BoundsClipper + ClippedPlaneSurface on the surface,
    // PokeInteractable + InteractableUnityEventWrapper on the button. Added by name so this compiles without the SDK.
    static bool AddPoke(GameObject button, GameObject surface)
    {
        try
        {
            var tPlane = FindType("Oculus.Interaction.Surfaces.PlaneSurface");
            var tClipper = FindType("Oculus.Interaction.Surfaces.BoundsClipper");
            var tIClipper = FindType("Oculus.Interaction.Surfaces.IBoundsClipper");
            var tClipped = FindType("Oculus.Interaction.Surfaces.ClippedPlaneSurface");
            var tPoke = FindType("Oculus.Interaction.PokeInteractable");
            var tWrap = FindType("Oculus.Interaction.InteractableUnityEventWrapper");
            if (tPlane == null || tClipper == null || tIClipper == null || tClipped == null || tPoke == null || tWrap == null) return false;

            var plane = surface.AddComponent(tPlane);
            var facing = tPlane.GetProperty("Facing");
            facing.SetValue(plane, Enum.Parse(facing.PropertyType, "Forward"));
            tPlane.GetProperty("DoubleSided")?.SetValue(plane, false);

            var clipper = surface.AddComponent(tClipper);
            tClipper.GetProperty("Position").SetValue(clipper, Vector3.zero);
            tClipper.GetProperty("Size").SetValue(clipper, new Vector3(ButtonW, ButtonD, 0.02f));

            var clipped = surface.AddComponent(tClipped);
            var list = (IList)Activator.CreateInstance(typeof(List<>).MakeGenericType(tIClipper));
            list.Add(clipper);
            tClipped.GetMethod("InjectAllClippedPlaneSurface").Invoke(clipped, new object[] { plane, list });

            var poke = button.AddComponent(tPoke);
            tPoke.GetMethod("InjectAllPokeInteractable").Invoke(poke, new object[] { clipped });

            var wrap = button.AddComponent(tWrap);
            tWrap.GetMethod("InjectAllInteractableUnityEventWrapper").Invoke(wrap, new object[] { poke });
#if UNITY_EDITOR
            foreach (var c in new[] { plane, clipper, clipped, poke, wrap }) EditorUtility.SetDirty(c);
#endif
            return true;
        }
        catch (Exception e)
        {
            Debug.LogWarning("[ShapeSorter] Couldn't set up poking: " + e.Message);
            return false;
        }
    }

    static Type FindType(string fullName)
    {
        foreach (var a in AppDomain.CurrentDomain.GetAssemblies())
        {
            var t = a.GetType(fullName);
            if (t != null) return t;
        }
        return null;
    }

    static PhysicMat Slippery() =>
        new PhysicMat { name = "Slippery", dynamicFriction = 0.1f, staticFriction = 0.1f, frictionCombine = PhysicMaterialCombine.Minimum };

    static void Kill(UnityEngine.Object o)
    {
        if (Application.isPlaying) Destroy(o);
        else DestroyImmediate(o);
    }

#if UNITY_EDITOR
    // Added, or a setting changed (also runs when the scene opens: then nothing changed, so nothing is rebuilt).
    void Reset() => Schedule();
    void OnValidate() => Schedule();

    void Schedule()
    {
        if (Application.isPlaying) return;
        EditorApplication.delayCall -= DelayedBuild; // objects can't be made inside OnValidate
        EditorApplication.delayCall += DelayedBuild;
    }

    void DelayedBuild()
    {
        if (this == null || Application.isPlaying || EditorApplication.isPlayingOrWillChangePlaymode) return;
        if (EditorUtility.IsPersistent(this) || PrefabUtility.IsPartOfPrefabAsset(this)) return;
        if (layout != null && box != null && builtFor == Signature()) return;
        RebuildLayout();
    }

    string Signature()
    {
        var s = new System.Text.StringBuilder();
        s.Append(Mathf.Clamp(columns, 2, 5)).Append(BoxCarpetMargin).Append(BoxCarpetColor).Append(piecesCarpetGap)
         .Append(PiecesCarpetColor).Append(buttonDistance).Append(buttonGap).Append(paperSize).Append(paperDistance)
         .Append(LocalBounds().ToString("F4")).Append(transform.localScale.ToString("F4"));
        foreach (var b in buttons) s.Append('|').Append(b.name);
        return s.ToString();
    }

    [ContextMenu("Rebuild Layout")]
    public void RebuildLayout()
    {
        if (Application.isPlaying) { Debug.LogWarning("[ShapeSorter] Rebuild the layout in the editor, not in Play mode."); return; }
        BuildLayout();
        builtFor = Signature();
        EditorUtility.SetDirty(this);
        EditorSceneManager.MarkSceneDirty(gameObject.scene);
    }
#endif

    // Solid box part between the given local coordinates.
    PhysicMat slippery;

    GameObject Block(string name, float x0, float x1, float y0, float y1, float z0, float z1, Material mat) =>
        Cube(name, new Vector3((x0 + x1) / 2, (y0 + y1) / 2, (z0 + z1) / 2), new Vector3(x1 - x0, y1 - y0, z1 - z0), mat);

    GameObject Cube(string name, Vector3 localPos, Vector3 size, Material mat)
    {
        var go = Part(name, box, localPos, size, mat);
        go.GetComponent<Collider>().sharedMaterial = slippery;
        return go;
    }

    static GameObject Part(string name, Transform parent, Vector3 localPos, Vector3 size, Material mat, bool collider = true)
    {
        var go = GameObject.CreatePrimitive(PrimitiveType.Cube); // keeps its BoxCollider: solid
        go.name = name;
        go.transform.SetParent(parent, false);
        go.transform.localPosition = localPos;
        go.transform.localScale = size;
        go.GetComponent<Renderer>().sharedMaterial = mat;
        if (!collider) DestroyImmediate(go.GetComponent<Collider>());
        return go;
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
