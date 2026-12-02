using System.Collections.Generic;
using System.IO;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;
using UnityEngine.Rendering;
using UnityEngine.SceneManagement;

// Editor-only: place in an Editor folder (e.g. Assets/Editor).
// Tools > Generate Room Scene builds a steampunk Victorian parlour with a large game table in the centre
// (everything else sits on the walls) and saves it as Assets/Scenes/Room.unity.
// Materials are stored in Assets/Materials and reused if they already exist.
// The painting over the fireplace shows Assets/Textures/Painting.png (21:9 landscape).
// Tuned for Quest: matte materials, no reflections, one light, gaps between touching surfaces, low polygon counts.
public static class SceneGenerator
{
    public const string ScenePath = "Assets/Scenes/Room.unity";
    const string MaterialFolder = "Assets/Materials";

    // Interior dimensions (metres). Floor surface is y = 0.
    const float W = 7f;          // x: -3.5 .. 3.5
    const float D = 6f;          // z: -3 .. 3
    const float H = 3.4f;        // ceiling height
    const float T = 0.2f;        // wall thickness
    const float WainscotH = 0.95f;
    const float FriezeH = 0.35f; // plain plaster band between picture rail and ceiling
    const float DoorCasing = 0.14f; // width of the door casing; wall trim runs up to it

    const float WallClear = 0.075f; // wall-mounted things stand clear of the panelling

    static readonly Color WarmLight = new Color(1f, 0.72f, 0.42f);

    struct Opening
    {
        public float Center, Width, Bottom, Top;
        public bool Arched;
        public bool IsDoor => Bottom <= 0f;
        public float Spring => Arched ? Top - Width / 2 : Top;
    }

    static Opening ArchedWindow(float center) => new Opening { Center = center, Width = 1.1f, Bottom = WainscotH, Top = 2.9f, Arched = true };
    static Opening DoorOpening(float center) => new Opening { Center = center, Width = 1.0f, Bottom = 0f, Top = 2.4f };

    static readonly Dictionary<string, Mesh> meshCache = new Dictionary<string, Mesh>();
    static System.Random rng;

    static Material plaster, ceilingPlaster, wallGreen, walnut, darkWalnut, mahogany, floorBase;
    static Material leather, darkLeather, velvet, brass, copper, iron, blackIron, marble, glass, frosted, painting, unlitBulb;
    static Material bulbGlow, dialFace, wax, rugRed, rugNavy, rugGold, redEnamel, tableLeather;
    static Material blueprint, blueprintInk, jarGreen, jarAmber;
    static Material porcelain, tea, coffee, scone, jam, cream, icingPink, chocolate;
    static Material[] floorBoards, bookCloth, macaronColors;

    [MenuItem("Tools/Generate Room Scene")]
    static void Generate() => GenerateRoom();

    // Builds the room only and saves it to ScenePath, then closes it again. Returns ScenePath.
    // A top-level build script can call this, then open ScenePath and add the rig and the game box.
    public static string GenerateRoom()
    {
        // The room scene can't be rebuilt and saved over while it is open, so swap to an empty scene first.
        for (int i = 0; i < SceneManager.sceneCount; i++)
            if (SceneManager.GetSceneAt(i).path == ScenePath)
            {
                if (!EditorSceneManager.SaveCurrentModifiedScenesIfUserWantsTo()) return null;
                EditorSceneManager.NewScene(NewSceneSetup.EmptyScene, NewSceneMode.Single);
                break;
            }

        meshCache.Clear();
        rng = new System.Random(1887);

        var previous = SceneManager.GetActiveScene();
        var scene = EditorSceneManager.NewScene(NewSceneSetup.EmptyScene, NewSceneMode.Additive);
        SceneManager.SetActiveScene(scene);

        LoadMaterials();

        var room = Group("Parlour", null, Vector3.zero);
        BuildShell(room);
        BuildFloor(room);
        BuildCeiling(room);
        BuildFireplace(room);
        BuildPendantLight(room);
        BuildSconces(room);
        BuildBookshelf(room);
        BuildWallClock(room);
        BuildTeaTable(room);
        BuildSteamworks(room);
        BuildWorkshopWall(room);
        BuildGameTable(room);
        AddColliders(room);
        SetupEnvironment();

        Directory.CreateDirectory(Path.GetDirectoryName(ScenePath));
        EditorSceneManager.SaveScene(scene, ScenePath);
        AssetDatabase.SaveAssets();
        if (previous.IsValid()) SceneManager.SetActiveScene(previous);
        EditorSceneManager.CloseScene(scene, true);
        Debug.Log("Room scene saved to " + ScenePath);
        return ScenePath;
    }

    // =================================================================== Walls

    static void BuildShell(Transform room)
    {
        var shell = Group("Shell", room, Vector3.zero);
        Box("Floor Slab", shell, new Vector3(0, -0.08f, 0), new Vector3(W + 2 * T, 0.1f, D + 2 * T), floorBase, true);
        Box("Ceiling Slab", shell, new Vector3(0, H + 0.05f, 0), new Vector3(W + 2 * T, 0.1f, D + 2 * T), ceilingPlaster, true);

        // Each wall's local -Z faces into the room; local X runs along the wall.
        Wall("North Wall", shell, new Vector3(0, 0, D / 2 + T / 2), 0f, W + 2 * T, W / 2,
            new[] { ArchedWindow(-1.5f), ArchedWindow(1.5f) }, null, false);
        Wall("East Wall", shell, new Vector3(W / 2 + T / 2, 0, 0), 90f, D, D / 2,
            new Opening[0], new[] { new Vector2(-1.0f, 1.0f) }, true);     // chimney breast
        Wall("South Wall", shell, new Vector3(0, 0, -D / 2 - T / 2), 180f, W + 2 * T, W / 2,
            new[] { DoorOpening(-2.0f) }, null, false);                      // door at world x = 2
        Wall("West Wall", shell, new Vector3(-W / 2 - T / 2, 0, 0), 270f, D, D / 2,
            new Opening[0], null, true);
    }

    static void Wall(string name, Transform parent, Vector3 position, float yaw, float length, float interiorHalf,
                     Opening[] openings, Vector2[] blocked, bool shortTrim)
    {
        var wall = Group(name, parent, position, yaw);
        var list = new List<Opening>(openings);
        list.Sort((a, b) => a.Center.CompareTo(b.Center));
        float face = -T / 2;

        // Structural plaster around the openings.
        float cursor = -length / 2;
        foreach (var o in list)
        {
            float l = o.Center - o.Width / 2, r = o.Center + o.Width / 2;
            WallPiece(wall, cursor, l, 0f, H);
            if (!o.IsDoor) WallPiece(wall, l, r, 0f, o.Bottom);
            WallPiece(wall, l, r, o.Top, H);
            cursor = r;
        }
        WallPiece(wall, cursor, length / 2, 0f, H);

        var lowSkips = new List<Vector2>();
        foreach (var o in list)
        {
            float l = o.Center - o.Width / 2, r = o.Center + o.Width / 2;
            if (o.IsDoor) lowSkips.Add(new Vector2(l - DoorCasing, r + DoorCasing)); // wainscot ends exactly at the casing's outer edge
            if (o.Arched) Spandrels(wall, o);
            if (o.IsDoor) Door(wall, o); else Window(wall, o);
        }
        if (blocked != null) lowSkips.AddRange(blocked);

        // Trim joints: north/south trim runs into the corners; east/west trim stops at the face of the
        // matching north/south piece. Everything stops at the chimney breast, whose sides have their own trim.
        foreach (var s in Spans(-interiorHalf, interiorHalf, lowSkips))
            Wainscot(wall, s.x, s.y, face, IsCorner(s.x, interiorHalf), IsCorner(s.y, interiorHalf), shortTrim);

        var trimSkips = new List<Vector2>();
        if (blocked != null) trimSkips.AddRange(blocked);
        foreach (var s in Spans(-interiorHalf, interiorHalf, trimSkips))
        {
            bool c0 = IsCorner(s.x, interiorHalf), c1 = IsCorner(s.y, interiorHalf);
            TrimRun(wall, "Picture Rail", s, c0, c1, shortTrim, 0.03f, H - FriezeH, 0.04f, face, walnut);
            TrimRun(wall, "Cornice Lower", s, c0, c1, shortTrim, 0.06f, H - 0.17f, 0.06f, face, ceilingPlaster);
            TrimRun(wall, "Cornice Upper", s, c0, c1, shortTrim, 0.12f, H - 0.07f, 0.14f, face, ceilingPlaster);
        }
    }

    static bool IsCorner(float x, float interiorHalf) => Mathf.Abs(Mathf.Abs(x) - interiorHalf) < 0.001f;

    // A straight moulding along a wall, 'depth' deep from the wall face. At room corners north/south pieces run into
    // the corner and east/west pieces stop at the north/south piece's face.
    static void TrimRun(Transform wall, string name, Vector2 span, bool corner0, bool corner1, bool minorWall,
                        float depth, float y, float height, float face, Material mat)
    {
        float cut = minorWall ? depth : 0f;
        float a = span.x + (corner0 ? cut : 0f), b = span.y - (corner1 ? cut : 0f);
        if (b - a < 0.01f) return;
        Box(name, wall, new Vector3((a + b) / 2, y, face - depth / 2), new Vector3(b - a, height, depth), mat);
    }

    static IEnumerable<Vector2> Spans(float from, float to, List<Vector2> skips)
    {
        skips.Sort((a, b) => a.x.CompareTo(b.x));
        float cursor = from;
        foreach (var s in skips)
        {
            if (s.x > cursor + 0.02f) yield return new Vector2(cursor, Mathf.Min(s.x, to));
            cursor = Mathf.Max(cursor, s.y);
        }
        if (to > cursor + 0.02f) yield return new Vector2(cursor, to);
    }

    static void WallPiece(Transform wall, float x0, float x1, float y0, float y1)
    {
        if (x1 - x0 < 0.001f || y1 - y0 < 0.001f) return;
        if (y0 <= 0f) y0 = -0.02f;
        // Green wall up to the picture rail, off-white plaster frieze above it (the rail covers the seam).
        const float split = H - FriezeH;
        float g1 = Mathf.Min(y1, split), p0 = Mathf.Max(y0, split);
        if (g1 - y0 > 0.001f) Box("Wall", wall, new Vector3((x0 + x1) / 2, (y0 + g1) / 2, 0), new Vector3(x1 - x0, g1 - y0, T), wallGreen, true);
        if (y1 - p0 > 0.001f) Box("Wall Frieze", wall, new Vector3((x0 + x1) / 2, (p0 + y1) / 2, 0), new Vector3(x1 - x0, y1 - p0, T), plaster, true);
    }

    // Dark walnut panelling with raised panels, baseboard and chair rail.
    static void Wainscot(Transform wall, float a, float b, float face, bool corner0, bool corner1, bool minorWall)
    {
        var span = new Vector2(a, b);
        // Panelling backing and raised panels.
        float cut = minorWall ? 0.02f : 0f;
        float pa = a + (corner0 ? cut : 0f), pb = b - (corner1 ? cut : 0f), len = pb - pa;
        Box("Wainscot", wall, new Vector3((pa + pb) / 2, (WainscotH - 0.06f) / 2, face - 0.01f), new Vector3(len, WainscotH - 0.06f, 0.02f), darkWalnut);
        int n = Mathf.Max(1, Mathf.RoundToInt(len / 0.65f));
        float pw = len / n;
        if (pw >= 0.25f)
            for (int i = 0; i < n; i++)
            {
                float x = pa + pw * (i + 0.5f);
                Box("Panel", wall, new Vector3(x, 0.515f, face - 0.03f), new Vector3(pw - 0.14f, 0.53f, 0.02f), walnut);
                Box("Panel Field", wall, new Vector3(x, 0.515f, face - 0.045f), new Vector3(pw - 0.26f, 0.41f, 0.01f), walnut);
            }

        TrimRun(wall, "Baseboard", span, corner0, corner1, minorWall, 0.05f, 0.1f, 0.2f, face, darkWalnut);
        TrimRun(wall, "Chair Rail", span, corner0, corner1, minorWall, 0.06f, WainscotH - 0.03f, 0.06f, face, walnut);
    }

    // Green wall fill above the arch springing line. The arch casing covers the curved edge.
    static void Spandrels(Transform wall, Opening o)
    {
        float r = o.Width / 2, sp = o.Spring;
        var rightArc = ArcPoints(r, 0, 90, 6);
        var leftArc = ArcPoints(r, 90, 180, 6);
        MeshObj("Spandrel R", wall, ExtrudeFan(null, new Vector2(r, r), rightArc, false, T, Vector2.zero, 1f), wallGreen, new Vector3(o.Center, sp, 0));
        MeshObj("Spandrel L", wall, ExtrudeFan(null, new Vector2(-r, r), leftArc, false, T, Vector2.zero, 1f), wallGreen, new Vector3(o.Center, sp, 0));
    }

    static void Window(Transform wall, Opening o)
    {
        var g = Group("Arched Window", wall, new Vector3(o.Center, 0, 0));
        float w = o.Width, r = w / 2, sp = o.Spring, b = o.Bottom, face = -T / 2;
        const float lin = 0.04f, sash = 0.06f, sz = 0.03f, sd = 0.05f, m = 0.022f, cw = 0.12f;

        // Lining.
        Box("Jamb L", g, new Vector3(-r + lin / 2, (b + sp) / 2, 0), new Vector3(lin, sp - b, T), walnut);
        Box("Jamb R", g, new Vector3(r - lin / 2, (b + sp) / 2, 0), new Vector3(lin, sp - b, T), walnut);
        MeshObj("Arch Lining", g, ArcBand(r - lin, r, T), walnut, new Vector3(0, sp, 0));

        // Sash with multi-pane muntins and fan light.
        float fr = r - lin, gi = fr - sash;
        Box("Sash L", g, new Vector3(-fr + sash / 2, (b + sp) / 2, sz), new Vector3(sash, sp - b, sd), darkWalnut);
        Box("Sash R", g, new Vector3(fr - sash / 2, (b + sp) / 2, sz), new Vector3(sash, sp - b, sd), darkWalnut);
        Box("Sash Bottom", g, new Vector3(0, b + sash / 2, sz), new Vector3(2 * fr, sash, sd), darkWalnut);
        Box("Sash Transom", g, new Vector3(0, sp, sz), new Vector3(2 * fr, 0.04f, sd), darkWalnut);
        MeshObj("Sash Arch", g, ArcBand(gi, fr, sd), darkWalnut, new Vector3(0, sp, sz));
        for (int i = 1; i < 3; i++)
            Box("Muntin", g, new Vector3(-gi + 2 * gi * i / 3f, (b + sp) / 2, sz), new Vector3(m, sp - b, 0.03f), darkWalnut);
        for (int i = 1; i < 4; i++)
            Box("Muntin", g, new Vector3(0, b + sash + (sp - b - sash) * i / 4f, sz), new Vector3(2 * gi, m, 0.03f), darkWalnut);
        foreach (var a in new[] { 45f, 90f, 135f })
        {
            var dir = new Vector3(Mathf.Cos(a * Mathf.Deg2Rad), Mathf.Sin(a * Mathf.Deg2Rad), 0);
            Prim(PrimitiveType.Cube, "Fan Muntin", g, new Vector3(0, sp, sz) + dir * gi * 0.6f, new Vector3(gi * 0.8f, m, 0.03f), darkWalnut, Quaternion.Euler(0, 0, a));
        }
        MeshObj("Fan Hub", g, ArcBand(gi * 0.2f, gi * 0.2f + m, 0.03f), darkWalnut, new Vector3(0, sp, sz));
        NoShadow(Box("Glass", g, new Vector3(0, (b + sp) / 2, sz), new Vector3(2 * gi, sp - b, 0.006f), frosted));
        NoShadow(MeshObj("Fan Glass", g, HalfDisc(gi, 0.006f), frosted, new Vector3(0, sp, sz)));

        // Sill, casing and keystone.
        Box("Sill", g, new Vector3(0, b + 0.01f, -0.05f), new Vector3(w + 0.24f, 0.05f, T + 0.1f), walnut);
        Box("Casing L", g, new Vector3(-r - cw / 2, (b + sp) / 2, face - 0.015f), new Vector3(cw, sp - b, 0.03f), walnut);
        Box("Casing R", g, new Vector3(r + cw / 2, (b + sp) / 2, face - 0.015f), new Vector3(cw, sp - b, 0.03f), walnut);
        MeshObj("Casing Arch", g, ArcBand(r, r + cw, 0.03f), walnut, new Vector3(0, sp, face - 0.015f));
        Box("Keystone", g, new Vector3(0, o.Top + 0.06f, face - 0.025f), new Vector3(0.13f, 0.18f, 0.05f), darkWalnut);

        // Heavy velvet drapes on a brass rod.
        float rodHalf = r + cw + 0.4f, rodY = H - FriezeH + 0.07f;
        CylX("Curtain Rod", g, new Vector3(0, rodY, face - 0.13f), 0.02f, 2 * rodHalf, brass);
        MeshObj("Finial", g, Lathe("finial", FinialProfile), brass, new Vector3(rodHalf, rodY, face - 0.13f), Quaternion.Euler(0, 0, -90));
        MeshObj("Finial", g, Lathe("finial", FinialProfile), brass, new Vector3(-rodHalf, rodY, face - 0.13f), Quaternion.Euler(0, 0, 90));
        foreach (var s in new[] { -1f, 1f })
        {
            Box("Rod Bracket", g, new Vector3(s * (rodHalf - 0.1f), rodY, face - 0.07f), new Vector3(0.02f, 0.02f, 0.12f), brass);
            float cx = s * (r + cw + 0.13f);
            for (int k = 0; k < 5; k++)
            {
                float rad = 0.045f + 0.012f * ((k * 7) % 3);
                float z = face - 0.1f - (k % 2) * 0.03f;
                Prim(PrimitiveType.Cylinder, "Drape Fold", g, new Vector3(cx + (k - 2) * 0.07f, (0.02f + rodY) / 2, z),
                    new Vector3(2 * rad, (rodY - 0.02f) / 2, 2 * rad * 1.2f), velvet, Quaternion.identity);
            }
            // Rope loops round the front of the drapes (which span about cx-0.19 .. cx+0.2 and reach 0.21 m out),
            // then both ends run straight back to brass hooks: the inner one on the window casing, the outer one on the wall.
            float lx = cx + s * 0.03f, inner = lx - s * 0.25f, outer = lx + s * 0.25f;
            MeshObj("Tie Back", g, Torus("tiebackHalf", 0.25f, 0.015f, 180f, 12, 6), brass, new Vector3(lx, 1.0f, face - 0.11f), Quaternion.Euler(0, 180, 0), new Vector3(1f, 1f, 0.6f));
            CylZ("Tie Back Cord", g, new Vector3(inner, 1.0f, face - 0.07f), 0.015f, 0.08f, brass);
            CylZ("Tie Back Hook", g, new Vector3(inner, 1.0f, face - 0.0375f), 0.03f, 0.015f, brass);
            CylZ("Tie Back Cord", g, new Vector3(outer, 1.0f, face - 0.055f), 0.015f, 0.11f, brass);
            CylZ("Tie Back Hook", g, new Vector3(outer, 1.0f, face - 0.0075f), 0.03f, 0.015f, brass);
            MeshObj("Tassel", g, Lathe("tassel", TasselProfile), brass, new Vector3(outer, 0.985f, face - 0.11f));
        }
    }

    static void Door(Transform wall, Opening o)
    {
        var g = Group("Panelled Door", wall, new Vector3(o.Center, 0, 0));
        float w = o.Width, h = o.Top, face = -T / 2;
        const float lin = 0.04f, cw = DoorCasing;

        Box("Jamb L", g, new Vector3(-w / 2 + lin / 2, h / 2, 0), new Vector3(lin, h, T), walnut);
        Box("Jamb R", g, new Vector3(w / 2 - lin / 2, h / 2, 0), new Vector3(lin, h, T), walnut);
        Box("Head", g, new Vector3(0, h - lin / 2, 0), new Vector3(w, lin, T), walnut);
        Box("Threshold", g, new Vector3(0, -0.015f, 0), new Vector3(w - 2 * lin, 0.03f, T), darkWalnut, true); // top flush with the floor (y = 0)

        // Four-panel leaf.
        float lw = w - 2 * lin - 0.006f, lh = h - lin - 0.005f, lz = face + 0.06f, front = lz - 0.025f;
        Box("Leaf", g, new Vector3(0, lh / 2, lz), new Vector3(lw, lh, 0.05f), mahogany, true); // sits on the floor, y = 0
        foreach (var s in new[] { -1f, 1f })
        {
            float px = s * lw / 4, pw = lw / 2 - 0.16f;
            RaisedPanel(g, new Vector3(px, 1.55f, front), pw, 1.0f);
            RaisedPanel(g, new Vector3(px, 0.52f, front), pw, 0.62f);
        }

        // Brass knob, escutcheon and hinges.
        float hx = lw / 2 - 0.1f;
        MeshObj("Knob", g, Lathe("knob", KnobProfile), brass, new Vector3(hx, 1.0f, front), Quaternion.Euler(-90, 0, 0));
        Box("Escutcheon", g, new Vector3(hx, 0.97f, front - 0.003f), new Vector3(0.07f, 0.22f, 0.006f), brass);
        Box("Keyhole", g, new Vector3(hx, 0.9f, front - 0.007f), new Vector3(0.01f, 0.03f, 0.002f), blackIron);
        foreach (var y in new[] { 0.3f, 1.2f, 2.1f })
            Box("Hinge", g, new Vector3(-lw / 2 + 0.01f, y, front - 0.004f), new Vector3(0.03f, 0.12f, 0.008f), brass);

        // Heavy casing with plinth blocks and a dentilled head. The casing (7.5 cm) stands proud of the chair rail
        // (6 cm) and its bead (6.7 cm), and the plinths (8.5 cm) of the baseboard (5 cm), so the wall trim dies into them.
        // The casing starts on top of the plinth (no overlapping volume) and the plinth is 5 mm wider on each side,
        // so no two faces share a plane: coplanar casing/plinth side faces were what flickered at the door foot.
        const float casingD = 0.075f, plinthD = 0.085f, entD = 0.085f, plinthH = 0.24f, plinthW = cw + 0.01f;
        foreach (var s in new[] { -1f, 1f })
        {
            Box("Casing", g, new Vector3(s * (w / 2 + cw / 2), (plinthH + h) / 2, face - casingD / 2), new Vector3(cw, h - plinthH, casingD), walnut);
            Box("Plinth Block", g, new Vector3(s * (w / 2 + cw / 2), plinthH / 2, face - plinthD / 2), new Vector3(plinthW, plinthH, plinthD), darkWalnut);
        }
        Box("Entablature", g, new Vector3(0, h + 0.1f, face - entD / 2), new Vector3(w + 2 * cw + 0.04f, 0.2f, entD), walnut);
        Box("Head Cap", g, new Vector3(0, h + 0.225f, face - 0.065f), new Vector3(w + 2 * cw + 0.14f, 0.05f, 0.13f), darkWalnut);
        for (int i = 0; i < 14; i++)
        {
            float x = -(w / 2 + cw) + (2 * (w / 2 + cw)) * (i + 0.5f) / 14f;
            Box("Dentil", g, new Vector3(x, h + 0.185f, face - entD - 0.015f), new Vector3(0.03f, 0.03f, 0.03f), darkWalnut);
        }
    }

    static void RaisedPanel(Transform parent, Vector3 frontCenter, float w, float h)
    {
        Box("Panel", parent, frontCenter + new Vector3(0, 0, -0.006f), new Vector3(w, h, 0.012f), mahogany);
        Box("Panel Field", parent, frontCenter + new Vector3(0, 0, -0.016f), new Vector3(w - 0.1f, h - 0.1f, 0.008f), mahogany);
    }

    // =================================================================== Floor and ceiling

    static Transform BuildFloor(Transform room)
    {
        var floor = Group("Floor", room, Vector3.zero);
        var builders = new[] { new MeshBuilder(), new MeshBuilder(), new MeshBuilder() };
        const float bw = 0.13f, bl = 1.4f;
        int rows = Mathf.CeilToInt(W / bw);
        for (int r = 0; r < rows; r++)
        {
            float x0 = -W / 2 + r * bw, x1 = Mathf.Min(x0 + bw, W / 2);
            float stagger = (r * 0.61f) % bl;
            int i = 0;
            for (float z = -D / 2 - stagger; z < D / 2; z += bl, i++)
            {
                float a = Mathf.Max(z, -D / 2), b = Mathf.Min(z + bl, D / 2);
                if (b - a < 0.01f) continue;
                builders[(r * 5 + i * 7) % 3].AddTop(new Vector3((x0 + x1) / 2, 0f, (a + b) / 2), x1 - x0, b - a);
            }
        }
        for (int k = 0; k < 3; k++)
            MeshObj("Floor Boards", floor, builders[k].Build("Floor Boards " + k), floorBoards[k], Vector3.zero);

        var col = new GameObject("Floor Collider").AddComponent<BoxCollider>();
        col.transform.SetParent(floor, false);
        col.center = new Vector3(0, -0.01f, 0);
        col.size = new Vector3(W, 0.02f, D);

        BuildRug(room, Vector3.zero, 3.4f, 2.4f); // centred under the game table
        return col.transform;
    }

    static void BuildRug(Transform room, Vector3 pos, float lx, float lz)
    {
        var g = Group("Persian Rug", room, pos);
        Box("Rug Border", g, new Vector3(0, 0.003f, 0), new Vector3(lx, 0.006f, lz), rugRed);
        Box("Rug Band", g, new Vector3(0, 0.005f, 0), new Vector3(lx - 0.2f, 0.01f, lz - 0.2f), rugGold);
        Box("Rug Inner Border", g, new Vector3(0, 0.007f, 0), new Vector3(lx - 0.3f, 0.014f, lz - 0.3f), rugRed);
        Box("Rug Field", g, new Vector3(0, 0.009f, 0), new Vector3(lx - 0.5f, 0.018f, lz - 0.5f), rugNavy);
        Prim(PrimitiveType.Cylinder, "Medallion", g, new Vector3(0, 0.011f, 0), new Vector3(lx * 0.36f, 0.011f, lz * 0.36f), rugGold, Quaternion.identity);
        Prim(PrimitiveType.Cylinder, "Medallion Center", g, new Vector3(0, 0.013f, 0), new Vector3(lx * 0.24f, 0.013f, lz * 0.24f), rugRed, Quaternion.identity);
        foreach (var c in Corners(lx / 2 - 0.42f, lz / 2 - 0.42f))
            Prim(PrimitiveType.Cylinder, "Corner Motif", g, new Vector3(c.x, 0.011f, c.y), new Vector3(0.22f, 0.011f, 0.22f), rugGold, Quaternion.identity);

        var fringe = new MeshBuilder();
        for (float z = -lz / 2 + 0.01f; z < lz / 2; z += 0.03f)
            foreach (var s in new[] { -1f, 1f })
                fringe.AddTop(new Vector3(s * (lx / 2 + 0.04f), 0.002f, z), 0.08f, 0.008f);
        MeshObj("Fringe", g, fringe.Build("Rug Fringe"), rugGold, Vector3.zero);
    }

    static void BuildCeiling(Transform room)
    {
        var c = Group("Coffered Ceiling", room, Vector3.zero);
        const float bw = 0.2f, bd = 0.22f;
        foreach (var x in new[] { -W / 6f, W / 6f })
        {
            Box("Beam", c, new Vector3(x, H - bd / 2, 0), new Vector3(bw, bd, D), darkWalnut);
            Box("Beam Molding", c, new Vector3(x, H - bd - 0.005f, 0), new Vector3(bw + 0.04f, 0.03f, D), walnut);
        }
        foreach (var z in new[] { -1f, 1f })
        {
            Box("Beam", c, new Vector3(0, H - (bd - 0.04f) / 2, z), new Vector3(W, bd - 0.04f, bw), darkWalnut);
            Box("Beam Molding", c, new Vector3(0, H - (bd - 0.04f) - 0.01f, z), new Vector3(W, 0.03f, bw + 0.04f), walnut);
        }
        foreach (var x in new[] { -W / 3f, 0f, W / 3f })
            foreach (var z in new[] { -2f, 0f, 2f })
            {
                float s = (x == 0f && z == 0f) ? 1.6f : 1f;
                MeshObj("Ceiling Rose", c, Lathe("rose", RoseProfile), ceilingPlaster, new Vector3(x, H, z), Quaternion.identity, Vector3.one * s);
            }
    }

    // =================================================================== Fireplace (east wall)

    static void BuildFireplace(Transform room)
    {
        // Same frame as the east wall's inner face: local -Z points into the room.
        var g = Group("Fireplace", room, new Vector3(W / 2, 0, 0), 90f);
        const float bw = 2.0f, bd = 0.4f;
        float bf = -bd;

        // The breast is green up to the picture rail and off-white above it, like the walls.
        const float split = H - FriezeH;
        Box("Chimney Breast", g, new Vector3(0, split / 2, -bd / 2), new Vector3(bw, split, bd), wallGreen, true);
        Box("Chimney Breast Frieze", g, new Vector3(0, (split + H) / 2, -bd / 2), new Vector3(bw, H - split, bd), plaster, true);
        foreach (var s in new[] { -1f, 1f })
        {
            float sx = s * (bw / 2 + 0.01f);
            Box("Side Wainscot", g, new Vector3(sx, (WainscotH - 0.06f) / 2, -(bd + 0.02f) / 2), new Vector3(0.02f, WainscotH - 0.06f, bd - 0.02f), darkWalnut);
            Box("Side Baseboard", g, new Vector3(s * (bw / 2 + 0.025f), 0.1f, -(bd + 0.05f) / 2), new Vector3(0.05f, 0.2f, bd - 0.05f), darkWalnut);
            Box("Side Chair Rail", g, new Vector3(s * (bw / 2 + 0.03f), WainscotH - 0.03f, -(bd + 0.06f) / 2), new Vector3(0.06f, 0.06f, bd - 0.06f), walnut);
            Box("Side Picture Rail", g, new Vector3(s * (bw / 2 + 0.015f), H - FriezeH, -(bd + 0.03f) / 2), new Vector3(0.03f, 0.04f, bd - 0.03f), walnut);
            Box("Side Cornice", g, new Vector3(s * (bw / 2 + 0.06f), H - 0.07f, -(bd + 0.12f) / 2), new Vector3(0.12f, 0.14f, bd - 0.12f), ceilingPlaster);
            Box("Side Cornice Lower", g, new Vector3(s * (bw / 2 + 0.03f), H - 0.17f, -(bd + 0.06f) / 2), new Vector3(0.06f, 0.06f, bd - 0.06f), ceilingPlaster);
        }
        Box("Breast Picture Rail", g, new Vector3(0, H - FriezeH, bf - 0.015f), new Vector3(bw + 0.06f, 0.04f, 0.03f), walnut);
        Box("Breast Cornice", g, new Vector3(0, H - 0.07f, bf - 0.06f), new Vector3(bw + 0.24f, 0.14f, 0.12f), ceilingPlaster);
        Box("Breast Cornice Lower", g, new Vector3(0, H - 0.17f, bf - 0.03f), new Vector3(bw + 0.12f, 0.06f, 0.06f), ceilingPlaster);

        // Marble surround with cast iron columns.
        // Pilasters and frieze run 8 cm past the breast sides (x 0.6 .. 1.08) so the side wainscot, baseboard and
        // chair rail (at most 6 cm proud) end against the pilaster's back instead of in mid-air.
        const float surroundHalf = bw / 2 + 0.08f, pilIn = 0.6f, pilX = (pilIn + surroundHalf) / 2;
        Box("Hearth", g, new Vector3(0, 0.03f, bf - 0.3f), new Vector3(2 * surroundHalf + 0.04f, 0.06f, 0.6f), marble, true);
        foreach (var s in new[] { -1f, 1f })
        {
            Box("Pilaster", g, new Vector3(s * pilX, 0.5f, bf - 0.05f), new Vector3(surroundHalf - pilIn, 1.0f, 0.1f), marble);
            MeshObj("Column", g, Lathe("fireColumn", ColumnProfile), brass, new Vector3(s * pilX, 0.06f, bf - 0.15f));
            Box("Corbel", g, new Vector3(s * pilX, 1.23f, bf - 0.17f), new Vector3(0.12f, 0.14f, 0.14f), mahogany);
        }
        Box("Frieze", g, new Vector3(0, 1.15f, bf - 0.05f), new Vector3(2 * surroundHalf, 0.3f, 0.1f), marble);
        MeshObj("Frieze Gear", g, Gear(14, 0.12f, 0.02f), brass, new Vector3(0, 1.15f, bf - 0.11f));
        CylZ("Frieze Gear Hub", g, new Vector3(0, 1.15f, bf - 0.125f), 0.03f, 0.02f, copper);
        Box("Mantel Shelf", g, new Vector3(0, 1.33f, bf - 0.17f), new Vector3(2 * surroundHalf + 0.08f, 0.06f, 0.34f), mahogany, true);
        CylX("Mantel Nosing", g, new Vector3(0, 1.31f, bf - 0.34f), 0.03f, 2 * surroundHalf + 0.08f, mahogany);

        // Cast iron arched insert and firebox.
        Box("Firebox Back", g, new Vector3(0, 0.52f, bf - 0.005f), new Vector3(1.2f, 0.92f, 0.01f), blackIron);
        foreach (var s in new[] { -1f, 1f })
            Box("Insert Side", g, new Vector3(s * 0.51f, 0.53f, bf - 0.025f), new Vector3(0.18f, 0.94f, 0.05f), iron);
        Box("Insert Top", g, new Vector3(0, 0.985f, bf - 0.025f), new Vector3(1.2f, 0.03f, 0.05f), iron);
        MeshObj("Insert Spandrel R", g, ExtrudeFan("fireSpandrelR", new Vector2(0.42f, 0.42f), ArcPoints(0.42f, 0, 90, 6), false, 0.05f, Vector2.zero, 1f), iron, new Vector3(0, 0.55f, bf - 0.025f));
        MeshObj("Insert Spandrel L", g, ExtrudeFan("fireSpandrelL", new Vector2(-0.42f, 0.42f), ArcPoints(0.42f, 90, 180, 6), false, 0.05f, Vector2.zero, 1f), iron, new Vector3(0, 0.55f, bf - 0.025f));
        MeshObj("Insert Arch", g, ArcBand(0.4f, 0.44f, 0.06f), brass, new Vector3(0, 0.55f, bf - 0.03f));

        // Grate with cold, unlit logs.
        foreach (var y in new[] { 0.12f, 0.2f, 0.28f })
            CylX("Grate Bar", g, new Vector3(0, y, bf - 0.3f), 0.012f, 0.6f, blackIron);
        foreach (var x in new[] { -0.28f, 0.28f })
            Box("Grate Leg", g, new Vector3(x, 0.15f, bf - 0.2f), new Vector3(0.03f, 0.3f, 0.22f), blackIron);
        Prim(PrimitiveType.Cylinder, "Log", g, new Vector3(0, 0.17f, bf - 0.18f), new Vector3(0.1f, 0.27f, 0.1f), darkWalnut, Quaternion.Euler(0, 12, 90));
        Prim(PrimitiveType.Cylinder, "Log", g, new Vector3(0.02f, 0.2f, bf - 0.24f), new Vector3(0.09f, 0.25f, 0.09f), darkWalnut, Quaternion.Euler(0, -15, 90));
        Prim(PrimitiveType.Cylinder, "Log", g, new Vector3(-0.05f, 0.27f, bf - 0.21f), new Vector3(0.08f, 0.22f, 0.08f), darkWalnut, Quaternion.Euler(0, 5, 90));

        // Brass fender.
        CylX("Fender Rail", g, new Vector3(0, 0.14f, bf - 0.58f), 0.015f, 1.7f, brass);
        foreach (var s in new[] { -1f, 1f })
        {
            CylZ("Fender Side", g, new Vector3(s * 0.85f, 0.14f, bf - 0.41f), 0.015f, 0.34f, brass); // stops short of the column
            MeshObj("Fender Post", g, Lathe("fenderPost", FenderPostProfile), brass, new Vector3(s * 0.85f, 0.06f, bf - 0.58f));
        }

        // Overmantel painting: 21:9 canvas in an ornate gilt frame, above the clock and candlesticks and below the picture rail.
        const float pw = 1.75f, ph = 0.75f, py = 2.355f, fw = 0.08f;
        float fz = bf - 0.045f;
        float canvasZ = bf - 0.03f;
        var canvas = new MeshBuilder();
        canvas.Face(new Vector3(-pw / 2, py - ph / 2, canvasZ), new Vector3(pw / 2, py - ph / 2, canvasZ),
            new Vector3(pw / 2, py + ph / 2, canvasZ), new Vector3(-pw / 2, py + ph / 2, canvasZ),
            Vector3.back, new Vector2(0, 0), new Vector2(1, 0), new Vector2(1, 1), new Vector2(0, 1));
        MeshObj("Painting", g, canvas.Build("Painting Canvas"), painting, Vector3.zero);
        Box("Painting Backing", g, new Vector3(0, py, bf - 0.02f), new Vector3(pw, ph, 0.01f), darkWalnut);
        foreach (var s in new[] { -1f, 1f })
        {
            Box("Frame Side", g, new Vector3(s * (pw / 2 + fw / 2), py, fz), new Vector3(fw, ph + 2 * fw, 0.06f), brass);
            Box("Frame Rail", g, new Vector3(0, py + s * (ph / 2 + fw / 2), fz), new Vector3(pw + 2 * fw, fw, 0.06f), brass);
            CylY("Frame Bead", g, new Vector3(s * (pw / 2 + 0.012f), py, bf - 0.08f), 0.012f, ph + 0.024f, brass);
            CylX("Frame Bead", g, new Vector3(0, py + s * (ph / 2 + 0.012f), bf - 0.08f), 0.012f, pw + 0.024f, brass);
            CylY("Frame Outer Roll", g, new Vector3(s * (pw / 2 + fw), py, bf - 0.075f), 0.02f, ph + 2 * fw, brass);
            CylX("Frame Outer Roll", g, new Vector3(0, py + s * (ph / 2 + fw), bf - 0.075f), 0.02f, pw + 2 * fw, brass);
        }
        foreach (var c in Corners(pw / 2 + fw / 2, ph / 2 + fw / 2))
            MeshObj("Frame Corner Rosette", g, Lathe("frameRosette", FrameRosetteProfile), brass, new Vector3(c.x, py + c.y, bf - 0.075f), Quaternion.Euler(-90, 0, 0));

        // Mantel garniture: clock and candlesticks (props face -Z here).
        MantelClock(g, new Vector3(0, 1.36f, bf - 0.18f), 180f);
        foreach (var s in new[] { -1f, 1f })
            Candlestick(g, new Vector3(s * 0.72f, 1.36f, bf - 0.18f));
    }

    static void MantelClock(Transform parent, Vector3 pos, float yaw)
    {
        var g = Group("Mantel Clock", parent, pos, yaw);
        foreach (var c in Corners(0.14f, 0.05f)) Sphere("Foot", g, new Vector3(c.x, 0.02f, c.y), 0.02f, brass);
        Box("Body", g, new Vector3(0, 0.16f, 0), new Vector3(0.34f, 0.24f, 0.14f), mahogany);
        CylZ("Arched Top", g, new Vector3(0, 0.28f, 0), 0.17f, 0.14f, mahogany);
        CylZ("Dial", g, new Vector3(0, 0.26f, 0.073f), 0.09f, 0.004f, dialFace);
        MeshObj("Bezel", g, Torus("clockBezel", 0.09f, 0.01f), brass, new Vector3(0, 0.26f, 0.076f), Quaternion.Euler(90, 0, 0));
        Hand(g, new Vector3(0, 0.26f, 0.08f), -30f, 0.065f, blackIron);
        Hand(g, new Vector3(0, 0.26f, 0.088f), 60f, 0.045f, blackIron, 0f, 0.02f);
        MeshObj("Finial", g, Lathe("finial", FinialProfile), brass, new Vector3(0, 0.44f, 0));
    }

    static void Candlestick(Transform parent, Vector3 pos)
    {
        var g = Group("Candlestick", parent, pos);
        MeshObj("Stick", g, Lathe("candlestick", CandlestickProfile), brass, Vector3.zero);
        CylY("Candle", g, new Vector3(0, 0.3f, 0), 0.012f, 0.12f, wax);
    }

    // =================================================================== Lighting fixtures

    // Single pendant lamp under the centre ceiling rose: cord, brass holder, a wide shade and one bulb facing down.
    static void BuildPendantLight(Transform room)
    {
        var g = Group("Pendant Light", room, Vector3.zero);
        const float rim = 2.4f, holderBottom = rim + 0.115f, roseBottom = H - 0.096f; // centre rose is scaled 1.6
        CylY("Cord", g, new Vector3(0, (holderBottom + 0.06f + roseBottom) / 2, 0), 0.008f, roseBottom - holderBottom - 0.06f + 0.01f, blackIron);
        CylY("Lamp Holder", g, new Vector3(0, holderBottom + 0.03f, 0), 0.025f, 0.06f, brass);
        MeshObj("Shade", g, Lathe("pendantShade", PendantShadeProfile, 14), brass, new Vector3(0, rim, 0));
        MeshObj("Bulb", g, Lathe("edison", EdisonProfile), bulbGlow, new Vector3(0, holderBottom + 0.005f, 0), Quaternion.Euler(180, 0, 0));
        // The room's only light, just under the bulb. Range 12 m is far past the farthest corner (~5 m), so it never
        // ends with a hard edge on a wall. No shadows.
        AddLight("Pendant Light", g, new Vector3(0, rim - 0.05f, 0), WarmLight, 2.5f, 12f, LightShadows.None);
        NoShadows(g);
    }

    static void BuildSconces(Transform room)
    {
        Sconce(room, new Vector3(W / 2, 1.85f, 1.55f), -90f);
        Sconce(room, new Vector3(W / 2, 1.85f, -1.55f), -90f);
        Sconce(room, new Vector3(-W / 2, 1.85f, 1.0f), 90f);
        Sconce(room, new Vector3(0.6f, 1.85f, -D / 2), 0f);
    }

    // Wall sconce; local +Z points out of the wall.
    static void Sconce(Transform parent, Vector3 pos, float yaw)
    {
        var g = Group("Gas Lamp Sconce", parent, pos, yaw);
        g.localPosition += g.localRotation * new Vector3(0, 0, 0.002f); // back plate sits on the wall, 2 mm proud
        MeshObj("Backplate", g, Lathe("sconcePlate", SconcePlateProfile), brass, Vector3.zero, Quaternion.Euler(90, 0, 0));
        MeshObj("Plate Gear", g, Gear(10, 0.05f, 0.01f), copper, new Vector3(0, 0, 0.04f));
        CylZ("Arm", g, new Vector3(0, 0, 0.11f), 0.01f, 0.14f, brass);
        Sphere("Elbow", g, new Vector3(0, 0, 0.18f), 0.02f, brass);
        CylY("Riser", g, new Vector3(0, 0.05f, 0.18f), 0.009f, 0.1f, brass);
        MeshObj("Cup", g, Lathe("cup", CupProfile), brass, new Vector3(0, 0.1f, 0.18f));
        MeshObj("Edison Bulb", g, Lathe("edison", EdisonProfile), unlitBulb, new Vector3(0, 0.155f, 0.18f));
        MeshObj("Tulip Shade", g, Lathe("tulip", TulipProfile), glass, new Vector3(0, 0.15f, 0.18f));
        NoShadows(g);
    }

    static void AddLight(string name, Transform parent, Vector3 pos, Color color, float intensity, float range, LightShadows shadows)
    {
        var light = new GameObject(name).AddComponent<Light>();
        light.transform.SetParent(parent, false);
        light.transform.localPosition = pos;
        light.type = LightType.Point;
        light.color = color;
        light.intensity = intensity;
        light.range = range;
        light.shadows = shadows;
    }

    // =================================================================== Bookshelf, clock, steamworks

    static void BuildBookshelf(Transform room)
    {
        var g = Group("Bookshelf", room, new Vector3(-W / 2 + WallClear, 0, -0.9f), 90f); // front faces +Z (into the room)
        const float w = 2.0f, d = 0.4f, h = 2.6f;
        float inner = w / 2 - 0.06f;

        Box("Back", g, new Vector3(0, h / 2, 0.01f), new Vector3(w - 0.12f, h, 0.02f), darkWalnut); // fits between the sides, no shared faces
        foreach (var s in new[] { -1f, 1f })
        {
            Box("Side", g, new Vector3(s * (w / 2 - 0.03f), h / 2, d / 2), new Vector3(0.06f, h, d), mahogany, true);
            Box("Pilaster", g, new Vector3(s * (w / 2 - 0.03f), h / 2, d + 0.01f), new Vector3(0.08f, h - 0.2f, 0.02f), walnut);
            MeshObj("Urn Finial", g, Lathe("urn", UrnProfile), brass, new Vector3(s * (w / 2 - 0.03f), h + 0.23f, d / 2));
        }
        Box("Divider", g, new Vector3(0, h / 2, d / 2), new Vector3(0.04f, h, d - 0.02f), mahogany);
        Box("Plinth", g, new Vector3(0, 0.06f, d / 2 + 0.02f), new Vector3(w + 0.08f, 0.12f, d + 0.04f), darkWalnut);
        Box("Crown", g, new Vector3(0, h + 0.04f, d / 2 + 0.04f), new Vector3(w + 0.16f, 0.08f, d + 0.08f), mahogany);
        Box("Crown Cap", g, new Vector3(0, h + 0.105f, d / 2 + 0.06f), new Vector3(w + 0.24f, 0.05f, d + 0.12f), darkWalnut);
        MeshObj("Crest Gear", g, Gear(10, 0.16f, 0.03f), brass, new Vector3(0, h + 0.28f, d / 2));

        const int levels = 5;
        float pitch = (h - 0.12f) / levels;
        var books = new MeshBuilder[bookCloth.Length];
        for (int i = 0; i < books.Length; i++) books[i] = new MeshBuilder();

        for (int k = 0; k <= levels; k++)
        {
            float y = 0.12f + k * pitch;
            if (k < levels) Box("Shelf", g, new Vector3(0, y + 0.015f, d / 2), new Vector3(w - 0.12f, 0.03f, d - 0.02f), mahogany);
            if (k == levels) break;

            float baseY = y + 0.03f;
            foreach (var bay in new[] { new Vector2(-inner, -0.02f), new Vector2(0.02f, inner) })
            {
                float x = bay.x + 0.01f;
                while (x < bay.y - 0.03f)
                {
                    if (rng.NextDouble() < 0.07 && x > bay.x + 0.1f && bay.y - x > 0.3f)
                    {
                        MeshObj("Shelf Gear", g, Gear(12, 0.1f, 0.02f), (rng.NextDouble() < 0.5) ? brass : copper, new Vector3(x + 0.12f, baseY + 0.1f, d * 0.6f));
                        x += 0.25f;
                        continue;
                    }
                    float bwid = 0.04f + (float)rng.NextDouble() * 0.04f;
                    if (x + bwid > bay.y - 0.005f) break;
                    float bh = 0.24f + (float)rng.NextDouble() * 0.12f;
                    float bdp = 0.22f + (float)rng.NextDouble() * 0.08f;
                    float front = d - 0.02f;
                    books[rng.Next(books.Length)].AddBox(new Vector3(x + bwid / 2, baseY + bh / 2, front - bdp / 2), new Vector3(bwid, bh, bdp));
                    x += bwid + 0.004f;
                }
            }
        }
        for (int i = 0; i < books.Length; i++)
            MeshObj("Books", g, books[i].Build("Books " + i), bookCloth[i], Vector3.zero);
    }

    // Round wall clock with exposed gears and a pendulum, on the west wall.
    static void BuildWallClock(Transform room)
    {
        var g = Group("Wall Clock", room, new Vector3(-W / 2 + WallClear, 1.95f, 2.2f), 90f); // local +Z into the room
        WallGear(g, new Vector3(0.26f, 0.2f, 0.005f), 14, 0.13f, copper, 10f);
        WallGear(g, new Vector3(-0.24f, -0.22f, 0.005f), 11, 0.1f, brass, 0f);
        CylZ("Case", g, new Vector3(0, 0, 0.035f), 0.3f, 0.07f, mahogany);
        MeshObj("Outer Bezel", g, Torus("clockOuterBezel", 0.3f, 0.018f), brass, new Vector3(0, 0, 0.07f), Quaternion.Euler(90, 0, 0));
        CylZ("Dial", g, new Vector3(0, 0, 0.072f), 0.26f, 0.004f, dialFace);
        MeshObj("Dial Bezel", g, Torus("clockDialBezel", 0.26f, 0.01f), brass, new Vector3(0, 0, 0.075f), Quaternion.Euler(90, 0, 0));
        for (int i = 0; i < 4; i++)
            Hand(g, new Vector3(0, 0, 0.08f), i * 90f, 0.23f, blackIron, 0.17f, 0.03f);
        Hand(g, new Vector3(0, 0, 0.088f), 300f, 0.14f, blackIron, 0f, 0.03f);
        Hand(g, new Vector3(0, 0, 0.096f), 40f, 0.2f, blackIron, 0f, 0.02f);
        Sphere("Center Cap", g, new Vector3(0, 0, 0.1f), 0.02f, brass);
        MeshObj("Crest Finial", g, Lathe("finial", FinialProfile), brass, new Vector3(0, 0.31f, 0.035f));

        // Pendulum hanging below.
        CylY("Pendulum Rod", g, new Vector3(0, -0.5f, 0.03f), 0.006f, 0.4f, brass);
        CylZ("Pendulum Bob", g, new Vector3(0, -0.72f, 0.03f), 0.07f, 0.012f, brass);
        MeshObj("Bob Gear", g, Gear(10, 0.05f, 0.01f), copper, new Vector3(0, -0.72f, 0.042f));
    }

    // Small tea table against the west wall under the clock, set for a tea party.
    static void BuildTeaTable(Transform room)
    {
        var g = Group("Tea Table", room, new Vector3(-W / 2 + WallClear, 0, 2.2f), 90f); // local +Z into the room, +X along the wall
        const float top = 0.7f, hw = 0.45f, dep = 0.5f;

        Box("Top", g, new Vector3(0, top - 0.02f, dep / 2), new Vector3(2 * hw, 0.04f, dep), mahogany, true);
        CylX("Edge Roll", g, new Vector3(0, top - 0.025f, dep), 0.02f, 2 * hw, mahogany);
        foreach (var s in new[] { -1f, 1f })
            CylZ("Edge Roll", g, new Vector3(s * hw, top - 0.025f, dep / 2), 0.02f, dep, mahogany);
        Box("Apron", g, new Vector3(0, top - 0.08f, dep - 0.05f), new Vector3(2 * hw - 0.1f, 0.08f, 0.02f), mahogany);
        Box("Apron", g, new Vector3(0, top - 0.08f, 0.05f), new Vector3(2 * hw - 0.1f, 0.08f, 0.02f), mahogany);
        foreach (var s in new[] { -1f, 1f })
            Box("Apron", g, new Vector3(s * (hw - 0.05f), top - 0.08f, dep / 2), new Vector3(0.02f, 0.08f, dep - 0.1f), mahogany);
        foreach (var c in Corners(hw - 0.05f, dep / 2 - 0.05f))
            MeshObj("Leg", g, Lathe("tableLeg", TableLegProfile), mahogany, new Vector3(c.x, 0, dep / 2 + c.y),
                null, new Vector3(0.7f, (top - 0.04f) / 0.76f, 0.7f));
        Box("Lower Shelf", g, new Vector3(0, 0.16f, dep / 2), new Vector3(2 * hw - 0.1f, 0.02f, dep - 0.1f), mahogany);

        // Teapot (left) and coffee pot (right) at the back.
        var teapot = new Vector3(-0.3f, top, 0.2f);
        MeshObj("Teapot", g, Lathe("teapot", TeapotProfile), porcelain, teapot);
        Prim(PrimitiveType.Cylinder, "Teapot Spout", g, teapot + new Vector3(0.09f, 0.075f, 0), new Vector3(0.018f, 0.04f, 0.018f), porcelain, Quaternion.Euler(0, 0, -55f));
        MeshObj("Teapot Handle", g, Torus("teapotHandle", 0.035f, 0.008f), porcelain, teapot + new Vector3(-0.075f, 0.065f, 0), Quaternion.Euler(90, 0, 0));

        var coffeePot = new Vector3(0.31f, top, 0.2f);
        MeshObj("Coffee Pot", g, Lathe("coffeePot", CoffeePotProfile), porcelain, coffeePot);
        Prim(PrimitiveType.Cylinder, "Coffee Pot Spout", g, coffeePot + new Vector3(-0.065f, 0.15f, 0), new Vector3(0.014f, 0.03f, 0.014f), porcelain, Quaternion.Euler(0, 0, 50f));
        MeshObj("Coffee Pot Handle", g, Torus("coffeeHandle", 0.04f, 0.007f), porcelain, coffeePot + new Vector3(0.05f, 0.11f, 0), Quaternion.Euler(90, 0, 0));

        // Front row: cups on saucers, sugar bowl and milk jug.
        const float fz = 0.41f;
        TeaCup(g, new Vector3(-0.33f, top, fz), tea);
        MeshObj("Sugar Bowl", g, Lathe("sugarBowl", SugarBowlProfile), porcelain, new Vector3(-0.16f, top, fz));
        TeaCup(g, new Vector3(0f, top, fz), coffee);
        MeshObj("Milk Jug", g, Lathe("milkJug", MilkJugProfile), porcelain, new Vector3(0.16f, top, fz));
        MeshObj("Milk Jug Handle", g, Torus("jugHandle", 0.018f, 0.005f), porcelain, new Vector3(0.195f, top + 0.045f, fz), Quaternion.Euler(90, 0, 0));
        TeaCup(g, new Vector3(0.33f, top, fz), tea);

        // Three-tier cake stand in the middle: scones, little cakes, macarons.
        var stand = Group("Cake Stand", g, new Vector3(0, top, 0.2f));
        CylY("Foot", stand, new Vector3(0, 0.01f, 0), 0.04f, 0.02f, brass);
        CylY("Rod", stand, new Vector3(0, 0.17f, 0), 0.006f, 0.3f, brass);
        MeshObj("Finial", stand, Lathe("finial", FinialProfile), brass, new Vector3(0, 0.32f, 0), null, Vector3.one * 0.6f);
        float[] plateY = { 0.04f, 0.16f, 0.27f }, plateR = { 0.13f, 0.1f, 0.075f };
        for (int i = 0; i < 3; i++)
            CylY("Plate", stand, new Vector3(0, plateY[i], 0), plateR[i], 0.008f, porcelain);

        for (int i = 0; i < 5; i++)
        {
            float a = i * 72f * Mathf.Deg2Rad;
            var p = new Vector3(Mathf.Cos(a) * 0.08f, plateY[0] + 0.004f, Mathf.Sin(a) * 0.08f);
            MeshObj("Scone", stand, Lathe("scone", SconeProfile), scone, p);
            Sphere("Cream", stand, p + new Vector3(0, 0.035f, 0), 0.012f, cream);
            Sphere("Jam", stand, p + new Vector3(0, 0.046f, 0), 0.007f, jam);
        }
        var cakeSpots = new[] { new Vector2(0.055f, 0), new Vector2(-0.055f, 0), new Vector2(0, 0.055f), new Vector2(0, -0.055f) };
        for (int i = 0; i < 4; i++)
        {
            var p = new Vector3(cakeSpots[i].x, plateY[1] + 0.004f, cakeSpots[i].y);
            Box("Little Cake", stand, p + new Vector3(0, 0.012f, 0), new Vector3(0.04f, 0.024f, 0.04f), i % 2 == 0 ? scone : chocolate);
            Box("Icing", stand, p + new Vector3(0, 0.028f, 0), new Vector3(0.042f, 0.008f, 0.042f), i % 2 == 0 ? icingPink : cream);
            Sphere("Cherry", stand, p + new Vector3(0, 0.037f, 0), 0.006f, jam);
        }
        for (int i = 0; i < 6; i++)
        {
            float a = i * 60f * Mathf.Deg2Rad;
            var p = new Vector3(Mathf.Cos(a) * 0.045f, plateY[2] + 0.004f, Mathf.Sin(a) * 0.045f);
            MeshObj("Macaron", stand, Lathe("macaron", MacaronProfile, 8), macaronColors[i % macaronColors.Length], p);
        }
    }

    static void TeaCup(Transform parent, Vector3 pos, Material drink)
    {
        MeshObj("Saucer", parent, Lathe("saucer", SaucerProfile), porcelain, pos);
        MeshObj("Cup", parent, Lathe("teacup", TeaCupProfile), porcelain, pos + new Vector3(0, 0.012f, 0));
        CylY("Drink", parent, pos + new Vector3(0, 0.012f + 0.043f, 0), 0.03f, 0.002f, drink);
        MeshObj("Cup Handle", parent, Torus("cupHandle", 0.015f, 0.004f), porcelain, pos + new Vector3(0.045f, 0.04f, 0), Quaternion.Euler(90, 0, 0));
    }

    // Copper pipework, gauges, valve and meshing gears on the south wall.
    static void BuildSteamworks(Transform room)
    {
        var g = Group("Steamworks", room, new Vector3(-1.5f, 0, -D / 2 + 0.02f), 0f); // local +Z into the room
        const float pz = 0.12f, pr = 0.04f, topY = 2.65f;

        foreach (var x in new[] { -0.8f, 0.9f })
        {
            CylY("Pipe", g, new Vector3(x, (topY + 0.02f) / 2, pz), pr, topY - 0.02f, copper);
            for (float y = 0.5f; y < topY; y += 0.8f)
            {
                Box("Pipe Bracket", g, new Vector3(x, y, pz / 2), new Vector3(0.05f, 0.03f, pz), brass);
                MeshObj("Pipe Collar", g, Torus("pipeCollar", pr + 0.005f, 0.008f), brass, new Vector3(x, y, pz));
            }
            Sphere("Elbow", g, new Vector3(x, topY, pz), pr * 1.25f, copper);
            CylY("Floor Flange", g, new Vector3(x, 0.02f, pz), pr * 1.8f, 0.04f, brass);
        }
        CylX("Header Pipe", g, new Vector3(0.05f, topY, pz), pr, 1.7f, copper);
        foreach (var x in new[] { -0.3f, 0.4f })
            CylX("Flange", g, new Vector3(x, topY, pz), pr * 1.6f, 0.03f, brass);
        CylY("Riser", g, new Vector3(0.9f, (topY + H) / 2, pz), pr * 0.8f, H - topY, copper);

        // Iron plate with three gauges.
        Box("Gauge Plate", g, new Vector3(0.05f, 1.55f, 0.012f), new Vector3(1.1f, 0.7f, 0.02f), iron);
        Gauge(g, new Vector3(-0.25f, 1.6f, 0.022f), 0.12f, 30f);
        Gauge(g, new Vector3(0.12f, 1.62f, 0.022f), 0.15f, -50f);
        Gauge(g, new Vector3(0.43f, 1.42f, 0.022f), 0.08f, 80f);

        // Valve on the left pipe.
        Sphere("Valve Body", g, new Vector3(-0.8f, 1.2f, pz), 0.07f, brass);
        CylZ("Valve Stem", g, new Vector3(-0.8f, 1.2f, pz + 0.1f), 0.012f, 0.12f, brass);
        MeshObj("Valve Wheel", g, Torus("valveWheel", 0.1f, 0.012f), copper, new Vector3(-0.8f, 1.2f, pz + 0.16f), Quaternion.Euler(90, 0, 0));
        for (int i = 0; i < 4; i++)
            Prim(PrimitiveType.Cube, "Spoke", g, new Vector3(-0.8f, 1.2f, pz + 0.16f), new Vector3(0.2f, 0.012f, 0.012f), copper, Quaternion.Euler(0, 0, i * 45f));

        // Three meshing gears above the plate.
        WallGear(g, new Vector3(-0.2f, 2.25f, 0.03f), 20, 0.25f, brass, 0f);
        WallGear(g, new Vector3(0.16f, 2.25f, 0.04f), 12, 0.14f, copper, 15f);
        WallGear(g, new Vector3(0.32f, 2.115f, 0.03f), 9, 0.1f, iron, 20f);
    }

    // Workshop corner on the south wall either side of the pipework: weapon display (left),
    // tool pegboard and shelf (right), blueprint by the door. Everything hangs on the wall.
    static void BuildWorkshopWall(Transform room)
    {
        // ---- Weapon display board between the west corner and the pipes.
        var wd = Group("Weapon Display", room, new Vector3(-2.9f, 0, -D / 2 + 0.03f)); // local +Z into the room
        const float bf = 0.025f; // board front
        Box("Board", wd, new Vector3(0, 1.75f, bf / 2), new Vector3(0.9f, 1.2f, bf), mahogany);
        foreach (var s in new[] { -1f, 1f })
        {
            Box("Frame", wd, new Vector3(0, 1.75f + s * 0.62f, 0.0175f), new Vector3(0.94f, 0.04f, 0.035f), walnut);
            Box("Frame", wd, new Vector3(s * 0.45f, 1.75f, 0.0175f), new Vector3(0.04f, 1.2f, 0.035f), walnut);
        }
        Box("Name Plate", wd, new Vector3(0, 2.28f, bf + 0.004f), new Vector3(0.2f, 0.045f, 0.008f), brass);

        Rifle(wd, new Vector3(0, 1.4f, bf + 0.035f), false);
        Rifle(wd, new Vector3(0, 1.74f, bf + 0.035f), true);
        Sabre(wd, new Vector3(0.01f, 2.1f, bf + 0.035f));

        // ---- Tool pegboard right of the pipes.
        var ws = Group("Workshop", room, new Vector3(-0.03f, 0, -D / 2 + 0.03f));
        const float pf = 0.02f, tz = 0.035f;
        Box("Pegboard", ws, new Vector3(0, 1.5f, pf / 2), new Vector3(0.8f, 0.6f, pf), darkWalnut);
        foreach (var s in new[] { -1f, 1f })
        {
            Box("Frame", ws, new Vector3(0, 1.5f + s * 0.32f, 0.015f), new Vector3(0.84f, 0.04f, 0.03f), walnut);
            Box("Frame", ws, new Vector3(s * 0.4f, 1.5f, 0.015f), new Vector3(0.04f, 0.6f, 0.03f), walnut);
        }

        // Spanners on pegs.
        float[] wx = { -0.33f, -0.25f, -0.17f }, wl = { 0.22f, 0.18f, 0.15f };
        for (int i = 0; i < 3; i++)
        {
            const float headY = 1.7f;
            MeshObj("Spanner Head", ws, Torus("spannerHead", 0.022f, 0.007f, 270f, 10, 6), iron, new Vector3(wx[i], headY, tz),
                Quaternion.Euler(0, 0, 45f) * Quaternion.Euler(90, 0, 0));
            Box("Spanner Handle", ws, new Vector3(wx[i], headY - 0.025f - wl[i] / 2, tz), new Vector3(0.022f, wl[i], 0.008f), iron);
            CylZ("Peg", ws, new Vector3(wx[i], headY, pf + 0.015f), 0.006f, 0.03f, brass);
        }
        WallGear(ws, new Vector3(-0.25f, 1.33f, tz), 10, 0.07f, copper, 0f);

        // Hammer resting on two pegs.
        CylY("Hammer Handle", ws, new Vector3(-0.04f, 1.52f, 0.04f), 0.012f, 0.3f, walnut);
        Box("Hammer Head", ws, new Vector3(-0.04f, 1.68f, 0.04f), new Vector3(0.12f, 0.035f, 0.035f), iron);
        foreach (var s in new[] { -1f, 1f })
            CylZ("Peg", ws, new Vector3(-0.04f + s * 0.035f, 1.652f, pf + 0.025f), 0.006f, 0.05f, brass);

        // Brass calipers.
        Box("Caliper Beam", ws, new Vector3(0.12f, 1.5f, 0.03f), new Vector3(0.018f, 0.28f, 0.006f), brass);
        Box("Caliper Jaw", ws, new Vector3(0.155f, 1.632f, 0.03f), new Vector3(0.07f, 0.015f, 0.006f), brass);
        Box("Caliper Slider", ws, new Vector3(0.15f, 1.48f, 0.034f), new Vector3(0.06f, 0.025f, 0.01f), brass);
        CylZ("Peg", ws, new Vector3(0.12f, 1.652f, pf + 0.015f), 0.006f, 0.03f, brass);

        // Screwdrivers hanging from a little rail, copper wire coil below.
        Box("Tool Rail", ws, new Vector3(0.25f, 1.675f, 0.035f), new Vector3(0.15f, 0.012f, 0.03f), brass);
        foreach (var x in new[] { 0.22f, 0.28f })
        {
            CylY("Screwdriver Handle", ws, new Vector3(x, 1.62f, 0.045f), 0.014f, 0.09f, x < 0.25f ? redEnamel : walnut);
            CylY("Screwdriver Shaft", ws, new Vector3(x, 1.515f, 0.045f), 0.008f, 0.12f, iron);
        }
        MeshObj("Wire Coil", ws, Torus("wireCoil", 0.05f, 0.01f), copper, new Vector3(0.25f, 1.32f, tz), Quaternion.Euler(90, 0, 0));
        CylZ("Peg", ws, new Vector3(0.25f, 1.36f, pf + 0.015f), 0.006f, 0.03f, brass);

        // Narrow shelf above with jars, a lantern, cogs and an oil can.
        const float shelfTop = 2.0625f;
        Box("Shelf", ws, new Vector3(-0.03f, shelfTop - 0.0125f, 0.08f), new Vector3(0.8f, 0.025f, 0.16f), walnut);
        foreach (var x in new[] { -0.35f, 0.29f })
        {
            Box("Bracket", ws, new Vector3(x, 1.975f, 0.01f), new Vector3(0.02f, 0.12f, 0.02f), blackIron);
            Prim(PrimitiveType.Cube, "Bracket Strut", ws, new Vector3(x, 1.98f, 0.06f), new Vector3(0.02f, 0.17f, 0.02f), blackIron, Quaternion.Euler(45, 0, 0));
        }
        float[] jx = { -0.36f, -0.27f };
        for (int i = 0; i < 2; i++)
        {
            MeshObj("Jar", ws, Lathe("jar", JarProfile), i == 0 ? jarGreen : jarAmber, new Vector3(jx[i], shelfTop, 0.08f));
            CylY("Jar Lid", ws, new Vector3(jx[i], shelfTop + 0.106f, 0.08f), 0.036f, 0.012f, copper);
        }
        var lantern = new Vector3(-0.1f, shelfTop, 0.08f);
        CylY("Lantern Base", ws, lantern + new Vector3(0, 0.01f, 0), 0.05f, 0.02f, brass);
        CylY("Lantern Glass", ws, lantern + new Vector3(0, 0.09f, 0), 0.032f, 0.14f, unlitBulb);
        foreach (var c in Corners(0.035f, 0.035f))
            CylY("Lantern Post", ws, lantern + new Vector3(c.x, 0.095f, c.y), 0.005f, 0.15f, brass);
        MeshObj("Lantern Cap", ws, Lathe("lanternCap", LanternCapProfile), brass, lantern + new Vector3(0, 0.17f, 0));
        MeshObj("Lantern Ring", ws, Torus("lanternRing", 0.02f, 0.004f), brass, lantern + new Vector3(0, 0.255f, 0), Quaternion.Euler(90, 0, 0));
        MeshObj("Cog", ws, Gear(12, 0.06f, 0.02f), brass, new Vector3(0.08f, shelfTop + 0.06f, 0.05f), Quaternion.Euler(0, 0, 8f));
        MeshObj("Cog", ws, Gear(9, 0.045f, 0.02f), iron, new Vector3(0.18f, shelfTop + 0.045f, 0.09f), Quaternion.Euler(0, 0, 20f));
        var oilCan = new Vector3(0.28f, shelfTop, 0.08f);
        MeshObj("Oil Can", ws, Lathe("oilCan", OilCanProfile), copper, oilCan);
        Prim(PrimitiveType.Cylinder, "Oil Can Spout", ws, oilCan + new Vector3(-0.04f, 0.1f, 0), new Vector3(0.008f, 0.04f, 0.008f), brass, Quaternion.Euler(0, 0, 50f));

        // ---- Blueprint pinned up between the sconce and the door.
        var bp = Group("Blueprint", room, new Vector3(1.01f, 1.55f, -D / 2 + 0.03f));
        const float bw = 0.46f, bh = 0.6f, ink = -0.002f;
        Box("Sheet", bp, new Vector3(0, 0, -0.01f), new Vector3(bw, bh, 0.006f), blueprint);  // front at -0.007
        // Only chunky shapes (2-3 cm), at least 5 mm in front of the sheet: thin lines shimmer on Quest.
        MeshObj("Gear Outline", bp, Torus("bpGear", 0.11f, 0.012f, 360f, 16, 4), blueprintInk, new Vector3(0, 0.07f, ink), Quaternion.Euler(90, 0, 0), new Vector3(1, 0.3f, 1));
        CylZ("Gear Hub", bp, new Vector3(0, 0.07f, ink), 0.035f, 0.006f, blueprintInk);
        Box("Title Block", bp, new Vector3(0.06f, -0.2f, ink), new Vector3(0.26f, 0.07f, 0.006f), blueprintInk);
    }

    // Steampunk rifle lying along local X, muzzle to +X, back against -Z. Rests on two pegs.
    static void Rifle(Transform parent, Vector3 pos, bool scope)
    {
        var g = Group(scope ? "Scoped Rifle" : "Rifle", parent, pos);
        Box("Stock", g, new Vector3(-0.29f, -0.015f, 0), new Vector3(0.24f, 0.06f, 0.035f), walnut);
        Box("Butt", g, new Vector3(-0.385f, -0.02f, 0), new Vector3(0.05f, 0.085f, 0.04f), walnut);
        Box("Butt Plate", g, new Vector3(-0.415f, -0.02f, 0), new Vector3(0.01f, 0.085f, 0.042f), brass);
        Box("Wrist", g, new Vector3(-0.14f, -0.005f, 0), new Vector3(0.08f, 0.04f, 0.03f), walnut);
        Box("Receiver", g, new Vector3(-0.02f, 0.005f, 0), new Vector3(0.16f, 0.05f, 0.04f), brass);
        Box("Hammer", g, new Vector3(-0.09f, 0.035f, 0), new Vector3(0.012f, 0.02f, 0.01f), iron);
        MeshObj("Trigger Guard", g, Torus("triggerGuard", 0.02f, 0.004f, 180f, 8, 4), brass, new Vector3(-0.04f, -0.02f, 0), Quaternion.Euler(90, 0, 0));
        Box("Trigger", g, new Vector3(-0.04f, -0.028f, 0), new Vector3(0.005f, 0.02f, 0.005f), iron);
        Box("Forestock", g, new Vector3(0.16f, -0.005f, 0), new Vector3(0.2f, 0.035f, 0.03f), walnut);
        CylX("Barrel", g, new Vector3(0.23f, 0.012f, 0), 0.011f, 0.36f, iron);
        foreach (var x in new[] { 0.12f, 0.25f, 0.38f })
            CylX("Barrel Band", g, new Vector3(x, 0.012f, 0), 0.016f, 0.012f, brass);
        CylX("Muzzle", g, new Vector3(0.405f, 0.012f, 0), 0.015f, 0.025f, brass);
        CylX("Steam Line", g, new Vector3(0.2f, 0.03f, 0.012f), 0.006f, 0.28f, copper);
        CylZ("Gauge", g, new Vector3(-0.04f, 0.01f, 0.026f), 0.022f, 0.012f, brass);
        CylZ("Gauge Dial", g, new Vector3(-0.04f, 0.01f, 0.033f), 0.017f, 0.002f, dialFace);
        Prim(PrimitiveType.Cube, "Needle", g, new Vector3(-0.04f, 0.01f, 0.0355f), new Vector3(0.003f, 0.014f, 0.002f), blackIron, Quaternion.Euler(0, 0, -35f));
        if (scope)
        {
            CylX("Scope", g, new Vector3(0, 0.058f, 0), 0.016f, 0.22f, brass);
            foreach (var s in new[] { -1f, 1f })
            {
                CylX("Scope Lens Ring", g, new Vector3(s * 0.11f, 0.058f, 0), 0.019f, 0.02f, copper);
                Box("Scope Mount", g, new Vector3(s * 0.06f, 0.038f, 0), new Vector3(0.012f, 0.02f, 0.012f), iron);
            }
        }
        // Wall pegs from the board up to the rifle, with ball tips.
        foreach (var x in new[] { -0.25f, 0.18f })
        {
            float y = x < 0 ? -0.052f : -0.03f;
            CylZ("Peg", g, new Vector3(x, y, -0.005f), 0.007f, 0.06f, brass);
            Sphere("Peg Tip", g, new Vector3(x, y + 0.004f, 0.027f), 0.009f, brass);
        }
    }

    // Cavalry sabre along local X, hilt to the left, curved blade rising to the tip.
    static void Sabre(Transform parent, Vector3 pos)
    {
        var g = Group("Sabre", parent, pos);
        var mb = new MeshBuilder();
        const int n = 8;
        const float x0 = -0.235f, len = 0.6f, half = 0.003f;
        for (int i = 0; i < n; i++)
        {
            float t0 = (float)i / n, t1 = (float)(i + 1) / n;
            Vector3 Spine(float t) => new Vector3(x0 + len * t, 0.03f * t * t, 0);
            Vector3 Edge(float t) => Spine(t) - new Vector3(0, Mathf.Lerp(0.03f, 0f, Mathf.Pow(t, 3f)) + (t < 1f ? 0.004f : 0f), 0);
            foreach (var zs in new[] { 1f, -1f })
            {
                var dz = new Vector3(0, 0, zs * half);
                mb.Face(Edge(t0) + dz, Edge(t1) + dz, Spine(t1) + dz, Spine(t0) + dz, new Vector3(0, 0, zs),
                    new Vector2(t0, 0), new Vector2(t1, 0), new Vector2(t1, 1), new Vector2(t0, 1));
            }
            var up = Vector3.Cross(Spine(t1) - Spine(t0), Vector3.forward).normalized * -1f;
            mb.Face(Spine(t0) + new Vector3(0, 0, -half), Spine(t1) + new Vector3(0, 0, -half), Spine(t1) + new Vector3(0, 0, half), Spine(t0) + new Vector3(0, 0, half), up,
                new Vector2(t0, 0), new Vector2(t1, 0), new Vector2(t1, 1), new Vector2(t0, 1));
        }
        MeshObj("Blade", g, mb.Build("sabreBlade"), iron, Vector3.zero);

        CylX("Guard Cup", g, new Vector3(-0.238f, -0.01f, 0), 0.03f, 0.006f, brass);
        MeshObj("Knuckle Bow", g, Torus("knuckleBow", 0.065f, 0.005f, 180f, 10, 4), brass, new Vector3(-0.305f, -0.015f, 0), Quaternion.Euler(90, 0, 0), new Vector3(1, 1, 0.45f));
        CylX("Ferrule", g, new Vector3(-0.25f, -0.005f, 0), 0.015f, 0.01f, brass);
        CylX("Grip", g, new Vector3(-0.31f, -0.005f, 0), 0.013f, 0.11f, darkLeather);
        foreach (var x in new[] { -0.335f, -0.31f, -0.285f })
            CylX("Grip Wire", g, new Vector3(x, -0.005f, 0), 0.0145f, 0.005f, brass);
        Sphere("Pommel", g, new Vector3(-0.375f, -0.005f, 0), 0.018f, brass);

        foreach (var x in new[] { -0.18f, 0.18f })
        {
            float y = x < 0 ? -0.04f : -0.016f;
            CylZ("Peg", g, new Vector3(x, y, -0.005f), 0.006f, 0.06f, brass);
            Sphere("Peg Tip", g, new Vector3(x, y + 0.004f, 0.027f), 0.008f, brass);
        }
    }

    static void WallGear(Transform parent, Vector3 pos, int teeth, float radius, Material mat, float spin)
    {
        MeshObj("Gear", parent, Gear(teeth, radius, 0.03f), mat, pos, Quaternion.Euler(0, 0, spin));
        CylZ("Gear Hub", parent, pos + new Vector3(0, 0, 0.02f), radius * 0.25f, 0.03f, brass);
        CylZ("Axle", parent, pos + new Vector3(0, 0, 0.04f), radius * 0.08f, 0.03f, iron);
    }

    static void Gauge(Transform parent, Vector3 pos, float r, float needleAngle)
    {
        var g = Group("Pressure Gauge", parent, pos);
        CylZ("Case", g, new Vector3(0, 0, 0.025f), r + 0.01f, 0.05f, brass);
        CylZ("Face", g, new Vector3(0, 0, 0.051f), r * 0.92f, 0.004f, dialFace);
        MeshObj("Bezel", g, Torus("gaugeBezel" + r, r, 0.012f), brass, new Vector3(0, 0, 0.055f), Quaternion.Euler(90, 0, 0));
        Hand(g, new Vector3(0, 0, 0.058f), needleAngle, r * 0.75f, redEnamel);
        Sphere("Needle Cap", g, new Vector3(0, 0, 0.062f), 0.014f, brass);
    }

    // A thin bar rotated around a dial centre. Angle is clockwise from 12 o'clock.
    static void Hand(Transform parent, Vector3 center, float angle, float length, Material mat, float startAt = 0f, float width = 0.015f)
    {
        var rot = Quaternion.Euler(0, 0, -angle);
        float len = length - startAt;
        width = Mathf.Max(width, 0.015f); // thinner bars shimmer on Quest
        Prim(PrimitiveType.Cube, "Hand", parent, center + rot * new Vector3(0, startAt + len / 2, 0), new Vector3(width, len, 0.006f), mat, rot);
    }

    // =================================================================== Game table

    // Large ornate table in the centre of the room, at standing (waist) height for a VR play surface.
    const float TableL = 1.5f, TableW = 0.75f, TableH = 0.95f; // narrow enough to reach across, long enough for box + two spawn mats

    static void BuildGameTable(Transform room)
    {
        var g = Group("Game Table", room, Vector3.zero);
        const float topT = 0.05f, legInset = 0.12f, footH = 0.08f;
        float hx = TableL / 2, hz = TableW / 2;

        // Top with a rolled edge, brass corner caps and an inlaid leather play surface.
        Box("Top", g, new Vector3(0, TableH - topT / 2, 0), new Vector3(TableL, topT, TableW), mahogany, true);
        foreach (var s in new[] { -1f, 1f })
        {
            CylX("Edge Roll", g, new Vector3(0, TableH - 0.03f, s * hz), 0.028f, TableL, mahogany);
            CylZ("Edge Roll", g, new Vector3(s * hx, TableH - 0.03f, 0), 0.028f, TableW, mahogany);
        }
        foreach (var c in Corners(hx, hz))
            Sphere("Corner Cap", g, new Vector3(c.x, TableH - 0.03f, c.y), 0.036f, brass);
        // Leather play surface: a flat box named "Play Area" (local up = world up) with a solid BoxCollider so things
        // rest on the leather. Any game component is added to it by hand after generation.
        var surface = Box("Play Area", g, new Vector3(0, TableH + 0.005f, 0), new Vector3(TableL - 0.12f, 0.01f, TableW - 0.12f), tableLeather, true); // 1.38 x 0.63 m, 6 cm in from the edge
        surface.isStatic = false; // a game may parent spawned objects under it
        foreach (var s in new[] { -1f, 1f })
        {
            // Brass border between the play area (6 cm in from the edge) and the rolled edge; the short sides butt the long ones.
            Box("Brass Inlay", g, new Vector3(0, TableH + 0.006f, s * (hz - 0.05f)), new Vector3(TableL - 0.1f + 0.012f, 0.012f, 0.012f), brass);
            Box("Brass Inlay", g, new Vector3(s * (hx - 0.05f), TableH + 0.006f, 0), new Vector3(0.012f, 0.012f, TableW - 0.1f - 0.012f), brass);
        }

        // Apron with carved rosettes and a brass bead.
        float apronY = TableH - topT - 0.07f, ax = hx - legInset, az = hz - legInset;
        foreach (var s in new[] { -1f, 1f })
        {
            Box("Apron", g, new Vector3(0, apronY, s * az), new Vector3(2 * ax, 0.14f, 0.03f), mahogany);
            Box("Apron", g, new Vector3(s * ax, apronY, 0), new Vector3(0.03f, 0.14f, 2 * az), mahogany);
            CylX("Apron Bead", g, new Vector3(0, apronY - 0.07f, s * (az + 0.012f)), 0.012f, 2 * ax, brass);
            CylZ("Apron Bead", g, new Vector3(s * (ax + 0.012f), apronY - 0.07f, 0), 0.012f, 2 * az, brass);
            for (int i = -2; i <= 2; i++)
                MeshObj("Rosette", g, Lathe("apronRosette", RosetteProfile), mahogany, new Vector3(i * ax / 2.5f, apronY, s * (az + 0.015f)), Quaternion.Euler(s * 90f, 0, 0));
            MeshObj("Rosette", g, Lathe("apronRosette", RosetteProfile), mahogany, new Vector3(s * (ax + 0.015f), apronY, 0), Quaternion.Euler(0, 0, -s * 90f));
        }

        // Turned legs on brass ball-and-claw feet, with corner blocks.
        foreach (var c in Corners(ax, az))
        {
            var leg = Group("Leg", g, new Vector3(c.x, 0, c.y));
            Box("Corner Block", leg, new Vector3(0, apronY, 0), new Vector3(0.12f, 0.14f, 0.12f), mahogany);
            MeshObj("Turned Leg", leg, Lathe("tableLeg", TableLegProfile), mahogany, new Vector3(0, footH, 0));
            Sphere("Ball", leg, new Vector3(0, 0.045f, 0), 0.045f, brass);
            for (int k = 0; k < 4; k++)
            {
                var rot = Quaternion.Euler(0, k * 90f + 45f, 0);
                Prim(PrimitiveType.Sphere, "Claw", leg, rot * new Vector3(0.036f, 0.06f, 0), new Vector3(0.022f, 0.06f, 0.022f), darkWalnut, rot * Quaternion.Euler(0, 0, 30f));
            }
        }

        // Low H-stretcher with a turned urn in the middle.
        const float strY = 0.2f;
        foreach (var s in new[] { -1f, 1f })
            CylZ("Stretcher", g, new Vector3(s * ax, strY, 0), 0.025f, 2 * az, mahogany);
        CylX("Stretcher", g, new Vector3(0, strY, 0), 0.025f, 2 * ax, mahogany);
        MeshObj("Stretcher Urn", g, Lathe("urn", UrnProfile), brass, new Vector3(0, strY + 0.12f, 0));
    }

    // =================================================================== Environment

    // Solid furniture and decor: every mesh without a collider gets a box fitted to it, so hands and pieces can't pass
    // into the bookshelf, fireplace, wall ornaments and so on. The floor boards (flat, the floor has its own collider)
    // and the pendant light (overhead) are skipped. Box colliders are cheap and everything is static.
    static void AddColliders(Transform room)
    {
        foreach (var mf in room.GetComponentsInChildren<MeshFilter>(true))
        {
            if (mf.sharedMesh == null || mf.GetComponent<Collider>() != null) continue;
            if (IsUnder(mf.transform, "Floor") || IsUnder(mf.transform, "Pendant Light")) continue;
            var b = mf.sharedMesh.bounds;
            var col = mf.gameObject.AddComponent<BoxCollider>();
            col.center = b.center;
            col.size = Vector3.Max(b.size, Vector3.one * 0.002f);
        }
    }

    static bool IsUnder(Transform t, string groupName)
    {
        for (; t != null; t = t.parent) if (t.name == groupName) return true;
        return false;
    }

    static void SetupEnvironment()
    {
        // No outside: one pendant light plus bright flat ambient so nothing is too dark on Quest.
        RenderSettings.skybox = null;
        RenderSettings.ambientMode = AmbientMode.Flat;
        RenderSettings.ambientLight = new Color(0.62f, 0.57f, 0.5f);
        RenderSettings.reflectionIntensity = 0f;
        RenderSettings.fog = false;
    }

    // =================================================================== Profiles for turned (lathe) parts: (radius, height)

    static Vector2 P(float r, float y) => new Vector2(r, y);

    static readonly Vector2[] LowSphereProfile = { P(0, -0.5f), P(0.25f, -0.433f), P(0.433f, -0.25f), P(0.5f, 0), P(0.433f, 0.25f), P(0.25f, 0.433f), P(0, 0.5f) };
    static readonly Vector2[] FinialProfile = { P(0, 0), P(0.02f, 0), P(0.02f, 0.01f), P(0.01f, 0.02f), P(0.025f, 0.045f), P(0.028f, 0.06f), P(0.02f, 0.08f), P(0.008f, 0.1f), P(0, 0.12f) };
    static readonly Vector2[] TasselProfile = { P(0, -0.2f), P(0.04f, -0.2f), P(0.035f, -0.12f), P(0.02f, -0.06f), P(0.012f, -0.03f), P(0.02f, -0.015f), P(0.01f, 0), P(0, 0) };
    static readonly Vector2[] KnobProfile = { P(0, 0), P(0.03f, 0), P(0.03f, 0.005f), P(0.012f, 0.012f), P(0.01f, 0.04f), P(0.025f, 0.05f), P(0.032f, 0.065f), P(0.025f, 0.08f), P(0, 0.085f) };
    static readonly Vector2[] RoseProfile = { P(0, -0.06f), P(0.04f, -0.06f), P(0.06f, -0.045f), P(0.1f, -0.04f), P(0.14f, -0.03f), P(0.18f, -0.02f), P(0.2f, -0.01f), P(0.22f, 0), P(0, 0) };
    static readonly Vector2[] ColumnProfile = { P(0, 0), P(0.06f, 0), P(0.06f, 0.05f), P(0.045f, 0.08f), P(0.04f, 0.5f), P(0.05f, 0.52f), P(0.04f, 0.54f), P(0.035f, 0.86f), P(0.055f, 0.9f), P(0.06f, 0.94f), P(0, 0.94f) };
    static readonly Vector2[] FenderPostProfile = { P(0, 0), P(0.03f, 0), P(0.03f, 0.02f), P(0.015f, 0.04f), P(0.02f, 0.08f), P(0.03f, 0.1f), P(0, 0.12f) };
    static readonly Vector2[] CandlestickProfile = { P(0, 0), P(0.05f, 0), P(0.05f, 0.015f), P(0.02f, 0.04f), P(0.012f, 0.08f), P(0.022f, 0.1f), P(0.012f, 0.13f), P(0.01f, 0.2f), P(0.022f, 0.225f), P(0.025f, 0.24f), P(0, 0.24f) };
    static readonly Vector2[] PendantShadeProfile = { P(0, 0.085f), P(0.025f, 0.09f), P(0.13f, 0.005f), P(0.14f, 0), P(0.035f, 0.11f), P(0, 0.115f) }; // inner surface, rim, outer surface
    static readonly Vector2[] CupProfile = { P(0, 0), P(0.012f, 0), P(0.03f, 0.03f), P(0.035f, 0.05f), P(0.03f, 0.055f), P(0, 0.055f) };
    static readonly Vector2[] EdisonProfile = { P(0, 0), P(0.012f, 0), P(0.012f, 0.02f), P(0.028f, 0.05f), P(0.034f, 0.08f), P(0.03f, 0.11f), P(0.018f, 0.13f), P(0, 0.135f) };
    static readonly Vector2[] TulipProfile = { P(0.02f, 0), P(0.04f, 0.03f), P(0.06f, 0.08f), P(0.065f, 0.13f), P(0.072f, 0.15f) };
    static readonly Vector2[] SconcePlateProfile = { P(0, 0), P(0.06f, 0), P(0.06f, 0.01f), P(0.04f, 0.025f), P(0.015f, 0.035f), P(0, 0.035f) };
    static readonly Vector2[] UrnProfile = { P(0, -0.1f), P(0.04f, -0.1f), P(0.04f, -0.09f), P(0.02f, -0.07f), P(0.05f, -0.03f), P(0.045f, 0.0f), P(0.02f, 0.03f), P(0.03f, 0.05f), P(0, 0.08f) };
    static readonly Vector2[] TableLegProfile = { P(0, 0), P(0.045f, 0), P(0.05f, 0.03f), P(0.04f, 0.06f), P(0.055f, 0.12f), P(0.068f, 0.2f), P(0.05f, 0.28f), P(0.035f, 0.33f), P(0.045f, 0.36f), P(0.035f, 0.4f), P(0.04f, 0.55f), P(0.05f, 0.62f), P(0.04f, 0.66f), P(0.055f, 0.68f), P(0.055f, 0.76f), P(0, 0.76f) };
    static readonly Vector2[] FrameRosetteProfile = { P(0, 0), P(0.055f, 0), P(0.055f, 0.01f), P(0.04f, 0.025f), P(0.03f, 0.03f), P(0.015f, 0.04f), P(0, 0.042f) };
    static readonly Vector2[] TeapotProfile = { P(0, 0), P(0.045f, 0), P(0.065f, 0.03f), P(0.072f, 0.06f), P(0.065f, 0.09f), P(0.045f, 0.11f), P(0.03f, 0.115f), P(0.012f, 0.13f), P(0.008f, 0.145f), P(0, 0.15f) };
    static readonly Vector2[] CoffeePotProfile = { P(0, 0), P(0.05f, 0), P(0.05f, 0.01f), P(0.04f, 0.03f), P(0.045f, 0.12f), P(0.05f, 0.16f), P(0.04f, 0.19f), P(0.025f, 0.2f), P(0.02f, 0.215f), P(0.008f, 0.23f), P(0, 0.235f) };
    static readonly Vector2[] SaucerProfile = { P(0, 0), P(0.045f, 0), P(0.06f, 0.008f), P(0.062f, 0.012f), P(0, 0.012f) };
    static readonly Vector2[] TeaCupProfile = { P(0, 0), P(0.022f, 0), P(0.035f, 0.04f), P(0.038f, 0.05f), P(0.032f, 0.05f), P(0.03f, 0.04f), P(0, 0.04f) };
    static readonly Vector2[] SugarBowlProfile = { P(0, 0), P(0.025f, 0), P(0.04f, 0.03f), P(0.04f, 0.045f), P(0.03f, 0.05f), P(0.032f, 0.055f), P(0.01f, 0.06f), P(0.008f, 0.07f), P(0, 0.072f) };
    static readonly Vector2[] MilkJugProfile = { P(0, 0), P(0.025f, 0), P(0.033f, 0.03f), P(0.028f, 0.06f), P(0.032f, 0.08f), P(0, 0.078f) };
    static readonly Vector2[] SconeProfile = { P(0, 0), P(0.028f, 0), P(0.03f, 0.02f), P(0.022f, 0.032f), P(0, 0.035f) };
    static readonly Vector2[] MacaronProfile = { P(0, 0), P(0.016f, 0.002f), P(0.018f, 0.007f), P(0.015f, 0.009f), P(0.016f, 0.012f), P(0.017f, 0.016f), P(0.012f, 0.02f), P(0, 0.021f) };
    static readonly Vector2[] JarProfile = { P(0, 0), P(0.033f, 0), P(0.035f, 0.01f), P(0.035f, 0.085f), P(0.028f, 0.095f), P(0.028f, 0.1f), P(0, 0.1f) };
    static readonly Vector2[] LanternCapProfile = { P(0, 0), P(0.055f, 0), P(0.05f, 0.01f), P(0.02f, 0.05f), P(0.012f, 0.06f), P(0.008f, 0.07f), P(0, 0.075f) };
    static readonly Vector2[] OilCanProfile = { P(0, 0), P(0.045f, 0), P(0.045f, 0.04f), P(0.03f, 0.08f), P(0.012f, 0.09f), P(0.01f, 0.1f), P(0, 0.1f) };
    static readonly Vector2[] RosetteProfile = { P(0, 0), P(0.035f, 0), P(0.035f, 0.006f), P(0.025f, 0.012f), P(0.018f, 0.02f), P(0, 0.024f) };

    // =================================================================== Procedural meshes

    class MeshBuilder
    {
        readonly List<Vector3> v = new List<Vector3>(), n = new List<Vector3>();
        readonly List<Vector2> uv = new List<Vector2>();
        readonly List<int> tris = new List<int>();

        public int Vert(Vector3 p, Vector3 normal, Vector2 t) { v.Add(p); n.Add(normal); uv.Add(t); return v.Count - 1; }
        public void Tri(int a, int b, int c) { tris.Add(a); tris.Add(b); tris.Add(c); }
        public void Quad(int a, int b, int c, int d) { Tri(a, b, c); Tri(a, c, d); }

        public void Face(Vector3 a, Vector3 b, Vector3 c, Vector3 d, Vector3 normal, Vector2 ta, Vector2 tb, Vector2 tc, Vector2 td)
        {
            Quad(Vert(a, normal, ta), Vert(b, normal, tb), Vert(c, normal, tc), Vert(d, normal, td));
        }

        public void AddTop(Vector3 c, float sx, float sz)
        {
            float x = sx / 2, z = sz / 2;
            Face(c + new Vector3(-x, 0, -z), c + new Vector3(x, 0, -z), c + new Vector3(x, 0, z), c + new Vector3(-x, 0, z), Vector3.up,
                new Vector2(0, 0), new Vector2(1, 0), new Vector2(1, 1), new Vector2(0, 1));
        }

        public void AddBox(Vector3 c, Vector3 size)
        {
            var h = size * 0.5f;
            foreach (var d in new[] { Vector3.right, Vector3.left, Vector3.up, Vector3.down, Vector3.forward, Vector3.back })
            {
                var u = Mathf.Abs(d.y) > 0.5f ? Vector3.right : Vector3.up;
                var w = Vector3.Cross(d, u);
                var fc = c + Vector3.Scale(d, h);
                var uu = Vector3.Scale(u, h);
                var ww = Vector3.Scale(w, h);
                Face(fc - uu - ww, fc + uu - ww, fc + uu + ww, fc - uu + ww, d, new Vector2(0, 0), new Vector2(1, 0), new Vector2(1, 1), new Vector2(0, 1));
            }
        }

        // Orients every triangle to match its vertex normals, so generators don't need to care about winding.
        public Mesh Build(string name)
        {
            for (int i = 0; i < tris.Count; i += 3)
            {
                int a = tris[i], b = tris[i + 1], c = tris[i + 2];
                var cross = Vector3.Cross(v[b] - v[a], v[c] - v[a]);
                if (Vector3.Dot(cross, n[a] + n[b] + n[c]) < 0f) { tris[i + 1] = c; tris[i + 2] = b; }
            }
            var m = new Mesh { name = name };
            if (v.Count > 65000) m.indexFormat = IndexFormat.UInt32;
            m.SetVertices(v);
            m.SetNormals(n);
            m.SetUVs(0, uv);
            m.SetTriangles(tris, 0);
            m.RecalculateBounds();
            m.RecalculateTangents();
            return m;
        }
    }

    static bool Cached(string key, out Mesh mesh) => meshCache.TryGetValue(key, out mesh);
    static Mesh Store(string key, Mesh mesh) { meshCache[key] = mesh; return mesh; }

    // Surface of revolution around Y. Profile runs from the bottom on the axis, outward, up, and back to the axis.
    static Mesh Lathe(string key, Vector2[] p, int seg = 10)
    {
        if (Cached("lathe" + key, out var cached)) return cached;
        var mb = new MeshBuilder();
        float vAcc = 0f;
        for (int i = 0; i < p.Length - 1; i++)
        {
            Vector2 a = p[i], b = p[i + 1], d = b - a;
            float len = d.magnitude;
            if (len < 1e-5f) continue;
            var n2 = new Vector2(d.y, -d.x) / len;
            for (int j = 0; j <= seg; j++)
            {
                float ang = 2f * Mathf.PI * j / seg, c = Mathf.Cos(ang), s = Mathf.Sin(ang);
                var nrm = new Vector3(n2.x * c, n2.y, n2.x * s);
                int i0 = mb.Vert(new Vector3(a.x * c, a.y, a.x * s), nrm, new Vector2((float)j / seg, vAcc));
                mb.Vert(new Vector3(b.x * c, b.y, b.x * s), nrm, new Vector2((float)j / seg, vAcc + len));
                if (j > 0) mb.Quad(i0 - 2, i0 - 1, i0 + 1, i0);
            }
            vAcc += len;
        }
        return Store("lathe" + key, mb.Build(key));
    }

    // Torus lying in the XZ plane.
    static Mesh Torus(string key, float R, float r, float arcDeg = 360f, int segU = 14, int segV = 6)
    {
        if (Cached("torus" + key, out var cached)) return cached;
        var mb = new MeshBuilder();
        for (int i = 0; i <= segU; i++)
        {
            float u = arcDeg * Mathf.Deg2Rad * i / segU;
            for (int j = 0; j <= segV; j++)
            {
                float vv = 2f * Mathf.PI * j / segV;
                var nrm = new Vector3(Mathf.Cos(vv) * Mathf.Cos(u), Mathf.Sin(vv), Mathf.Cos(vv) * Mathf.Sin(u));
                var pos = new Vector3((R + r * Mathf.Cos(vv)) * Mathf.Cos(u), r * Mathf.Sin(vv), (R + r * Mathf.Cos(vv)) * Mathf.Sin(u));
                mb.Vert(pos, nrm, new Vector2((float)i / segU, (float)j / segV));
            }
        }
        for (int i = 0; i < segU; i++)
            for (int j = 0; j < segV; j++)
            {
                int a = i * (segV + 1) + j, b = (i + 1) * (segV + 1) + j;
                mb.Quad(a, b, b + 1, a + 1);
            }
        return Store("torus" + key, mb.Build(key));
    }

    // Arched band (part of a thick ring) in the XY plane, centred on z = 0.
    static Mesh ArcBand(float r0, float r1, float depth, float a0 = 0f, float a1 = 180f, int seg = 12)
    {
        string key = $"arc{r0:F4}_{r1:F4}_{depth:F4}_{a0}_{a1}";
        if (Cached(key, out var cached)) return cached;
        var mb = new MeshBuilder();
        float zf = -depth / 2, zb = depth / 2;
        for (int k = 0; k < seg; k++)
        {
            float t0 = Mathf.Lerp(a0, a1, (float)k / seg) * Mathf.Deg2Rad, t1 = Mathf.Lerp(a0, a1, (float)(k + 1) / seg) * Mathf.Deg2Rad;
            var d0 = new Vector3(Mathf.Cos(t0), Mathf.Sin(t0), 0);
            var d1 = new Vector3(Mathf.Cos(t1), Mathf.Sin(t1), 0);
            var mid = (d0 + d1).normalized;
            Vector3 zF = new Vector3(0, 0, zf), zB = new Vector3(0, 0, zb);
            Vector2 u0 = Vector2.zero, u1 = Vector2.right, u2 = Vector2.one, u3 = Vector2.up;
            mb.Face(d0 * r0 + zF, d0 * r1 + zF, d1 * r1 + zF, d1 * r0 + zF, Vector3.back, u0, u1, u2, u3);
            mb.Face(d0 * r0 + zB, d0 * r1 + zB, d1 * r1 + zB, d1 * r0 + zB, Vector3.forward, u0, u1, u2, u3);
            mb.Face(d0 * r0 + zF, d1 * r0 + zF, d1 * r0 + zB, d0 * r0 + zB, -mid, u0, u1, u2, u3);
            mb.Face(d0 * r1 + zF, d1 * r1 + zF, d1 * r1 + zB, d0 * r1 + zB, mid, u0, u1, u2, u3);
            if (k == 0)
                mb.Face(d0 * r0 + zF, d0 * r1 + zF, d0 * r1 + zB, d0 * r0 + zB, new Vector3(d0.y, -d0.x, 0), u0, u1, u2, u3);
            if (k == seg - 1)
                mb.Face(d1 * r0 + zF, d1 * r1 + zF, d1 * r1 + zB, d1 * r0 + zB, new Vector3(-d1.y, d1.x, 0), u0, u1, u2, u3);
        }
        return Store(key, mb.Build("Arc Band"));
    }

    static Vector2[] ArcPoints(float r, float fromDeg, float toDeg, int seg)
    {
        var pts = new Vector2[seg + 1];
        for (int i = 0; i <= seg; i++)
        {
            float a = Mathf.Lerp(fromDeg, toDeg, (float)i / seg) * Mathf.Deg2Rad;
            pts[i] = new Vector2(Mathf.Cos(a) * r, Mathf.Sin(a) * r);
        }
        return pts;
    }

    // Extrudes a polygon that is star-shaped around 'apex' (fan triangulated) along Z. Pass key = null to skip caching.
    static Mesh ExtrudeFan(string key, Vector2 apex, Vector2[] pts, bool closed, float depth, Vector2 uvOffset, float uvScale)
    {
        if (key != null && Cached("fan" + key, out var cached)) return cached;
        var mb = new MeshBuilder();
        foreach (var z in new[] { -depth / 2, depth / 2 })
        {
            var nrm = z < 0 ? Vector3.back : Vector3.forward;
            int ia = mb.Vert(new Vector3(apex.x, apex.y, z), nrm, (apex + uvOffset) * uvScale);
            int first = -1;
            for (int i = 0; i < pts.Length; i++)
            {
                int idx = mb.Vert(new Vector3(pts[i].x, pts[i].y, z), nrm, (pts[i] + uvOffset) * uvScale);
                if (i == 0) first = idx; else mb.Tri(ia, idx - 1, idx);
            }
            if (closed) mb.Tri(ia, first + pts.Length - 1, first);
        }
        int edges = closed ? pts.Length : pts.Length - 1;
        for (int i = 0; i < edges; i++)
        {
            Vector2 p = pts[i], q = pts[(i + 1) % pts.Length], e = q - p;
            var nn = new Vector2(e.y, -e.x).normalized;
            if (Vector2.Dot(nn, (p + q) / 2 - apex) < 0) nn = -nn;
            float zf = -depth / 2, zb = depth / 2;
            mb.Face(new Vector3(p.x, p.y, zf), new Vector3(q.x, q.y, zf), new Vector3(q.x, q.y, zb), new Vector3(p.x, p.y, zb),
                new Vector3(nn.x, nn.y, 0), Vector2.zero, Vector2.right, Vector2.one, Vector2.up);
        }
        var mesh = mb.Build("Extrusion");
        return key != null ? Store("fan" + key, mesh) : mesh;
    }

    static Mesh HalfDisc(float r, float depth) =>
        ExtrudeFan($"half{r:F4}_{depth:F4}", Vector2.zero, ArcPoints(r, 0, 180, 12), false, depth, Vector2.zero, 1f);

    // Spur gear in the XY plane.
    static Mesh Gear(int teeth, float R, float depth)
    {
        string key = $"gear{teeth}_{R:F3}_{depth:F3}";
        if (Cached(key, out var cached)) return cached;
        float root = R - Mathf.Min(0.03f, R * 0.18f), step = 2f * Mathf.PI / teeth;
        var pts = new List<Vector2>();
        for (int k = 0; k < teeth; k++)
        {
            float a = k * step;
            foreach (var (f, rad) in new[] { (-0.5f, root), (-0.25f, root), (-0.15f, R), (0.15f, R), (0.25f, root) })
                pts.Add(new Vector2(Mathf.Cos(a + f * step), Mathf.Sin(a + f * step)) * rad);
        }
        return Store(key, ExtrudeFan(null, Vector2.zero, pts.ToArray(), true, depth, Vector2.zero, 1f));
    }

    // Wallpaper strip with UVs in wall space so the pattern lines up across pieces.
    // =================================================================== Materials and textures

    static void LoadMaterials()
    {
        plaster        = Mat("Plaster",        new Color(0.82f, 0.75f, 0.62f), 0.1f);
        ceilingPlaster = Mat("CeilingPlaster", new Color(0.88f, 0.83f, 0.72f), 0.08f);
        wallGreen      = Mat("WallGreen",      new Color(0.09f, 0.18f, 0.13f), 0.1f); // the walls themselves are solid green
        walnut         = Mat("Walnut",         new Color(0.32f, 0.2f, 0.12f), 0.55f);
        darkWalnut     = Mat("DarkWalnut",     new Color(0.18f, 0.11f, 0.07f), 0.5f);
        mahogany       = Mat("Mahogany",       new Color(0.36f, 0.13f, 0.08f), 0.6f);
        floorBase      = Mat("FloorGap",       new Color(0.06f, 0.04f, 0.03f), 0.1f);
        floorBoards = new[]
        {
            Mat("FloorBoardDark",  new Color(0.26f, 0.15f, 0.08f), 0.5f),
            Mat("FloorBoardMid",   new Color(0.3f, 0.18f, 0.1f), 0.52f),
            Mat("FloorBoardWarm",  new Color(0.34f, 0.2f, 0.11f), 0.48f),
        };
        leather     = Mat("OxbloodLeather",  new Color(0.34f, 0.06f, 0.05f), 0.55f);
        darkLeather = Mat("OxbloodLeatherDark", new Color(0.18f, 0.03f, 0.03f), 0.5f);
        velvet      = Mat("OxbloodVelvet",   new Color(0.4f, 0.05f, 0.08f), 0.12f);
        brass       = Mat("AgedBrass",       new Color(0.7f, 0.53f, 0.26f), 0.2f);
        copper      = Mat("Copper",          new Color(0.75f, 0.4f, 0.24f), 0.65f, 1f);
        iron        = Mat("Iron",            new Color(0.22f, 0.22f, 0.23f), 0.4f, 0.8f);
        blackIron   = Mat("BlackIron",       new Color(0.04f, 0.04f, 0.04f), 0.3f, 0.6f);
        marble      = Mat("GreenMarble",     new Color(0.07f, 0.12f, 0.1f), 0.88f);
        dialFace    = Mat("DialFace",        new Color(0.92f, 0.86f, 0.7f), 0.35f);
        wax         = Mat("CandleWax",       new Color(0.93f, 0.89f, 0.78f), 0.3f);
        rugRed      = Mat("RugRed",          new Color(0.42f, 0.06f, 0.07f), 0f);
        rugNavy     = Mat("RugNavy",         new Color(0.07f, 0.09f, 0.2f), 0f);
        rugGold     = Mat("RugGold",         new Color(0.68f, 0.5f, 0.22f), 0f);
        redEnamel   = Mat("RedEnamel",       new Color(0.55f, 0.06f, 0.05f), 0.6f);
        tableLeather = Mat("GreenTableLeather", new Color(0.08f, 0.2f, 0.12f), 0.35f);
        bookCloth = new[]
        {
            Mat("BookOxblood", new Color(0.36f, 0.07f, 0.07f), 0.3f),
            Mat("BookGreen",   new Color(0.1f, 0.22f, 0.14f), 0.3f),
            Mat("BookNavy",    new Color(0.1f, 0.12f, 0.25f), 0.3f),
            Mat("BookBrown",   new Color(0.3f, 0.19f, 0.11f), 0.3f),
            Mat("BookTan",     new Color(0.55f, 0.42f, 0.27f), 0.3f),
            Mat("BookBlack",   new Color(0.08f, 0.07f, 0.06f), 0.3f),
        };
        blueprint    = Mat("Blueprint",    new Color(0.12f, 0.25f, 0.5f), 0f);
        blueprintInk = Mat("BlueprintInk", new Color(0.5f, 0.6f, 0.7f), 0f);
        jarGreen     = Mat("JarGreen",     new Color(0.36f, 0.48f, 0.36f), 0.2f);
        jarAmber     = Mat("JarAmber",     new Color(0.62f, 0.4f, 0.14f), 0.2f);
        porcelain = Mat("Porcelain",  new Color(0.58f, 0.53f, 0.44f), 0.1f); // dull ivory, darker than the bulbs
        tea       = Mat("Tea",        new Color(0.4f, 0.18f, 0.06f), 0.2f);
        coffee    = Mat("Coffee",     new Color(0.15f, 0.08f, 0.04f), 0.2f);
        scone     = Mat("Scone",      new Color(0.78f, 0.58f, 0.32f), 0f);
        jam       = Mat("Jam",        new Color(0.55f, 0.07f, 0.09f), 0.2f);
        cream     = Mat("Cream",      new Color(0.66f, 0.6f, 0.5f), 0.1f);
        icingPink = Mat("IcingPink",  new Color(0.92f, 0.6f, 0.68f), 0.1f);
        chocolate = Mat("Chocolate",  new Color(0.3f, 0.17f, 0.1f), 0.1f);
        macaronColors = new[]
        {
            Mat("MacaronPink",     new Color(0.95f, 0.68f, 0.74f), 0f),
            Mat("MacaronMint",     new Color(0.66f, 0.88f, 0.74f), 0f),
            Mat("MacaronLavender", new Color(0.75f, 0.68f, 0.88f), 0f),
            Mat("MacaronLemon",    new Color(0.96f, 0.88f, 0.55f), 0f),
        };
        bulbGlow  = Emissive("EdisonGlow", new Color(1f, 0.7f, 0.4f), 1.6f);
        unlitBulb = Mat("UnlitBulbGlass", new Color(0.82f, 0.76f, 0.62f), 0.2f);
        glass = MakeGlass("OldGlass");
        frosted = Emissive("FrostedWindowGlass", new Color(0.72f, 0.75f, 0.72f), 0.25f);

        painting = Mat("OvermantelPainting", Color.white, 0.25f);
        const string paintingPath = "Assets/Textures/Painting.png";
        var art = AssetDatabase.LoadAssetAtPath<Texture2D>(paintingPath);
        var tint = art != null ? Color.white : new Color(0.55f, 0.5f, 0.44f);
        if (art == null) Debug.Log($"No painting image found. Put a 21:9 landscape image at {paintingPath} and run Tools > Generate Room Scene again.");
        painting.color = tint;
        if (painting.HasProperty("_BaseColor")) painting.SetColor("_BaseColor", tint);
        painting.mainTexture = art;
        if (painting.HasProperty("_BaseMap")) painting.SetTexture("_BaseMap", art);
        EditorUtility.SetDirty(painting);
    }

    static Material LoadExisting(string name, out string path)
    {
        Directory.CreateDirectory(MaterialFolder);
        path = $"{MaterialFolder}/{name}.mat";
        return AssetDatabase.LoadAssetAtPath<Material>(path);
    }

    // Creates the material, or updates it if it already exists. Everything is matte for Quest:
    // no metallic, low smoothness, no specular highlights and no environment reflections.
    static Material Mat(string name, Color color, float smoothness, float metallic = 0f, Texture2D texture = null)
    {
        var m = LoadExisting(name, out var path);
        if (m == null)
        {
            var shader = Shader.Find("Universal Render Pipeline/Lit") ?? Shader.Find("Standard");
            m = new Material(shader);
            AssetDatabase.CreateAsset(m, path);
        }
        smoothness = Mathf.Min(smoothness, 0.2f);
        m.color = color;
        if (m.HasProperty("_BaseColor")) m.SetColor("_BaseColor", color);
        if (m.HasProperty("_Smoothness")) m.SetFloat("_Smoothness", smoothness);
        if (m.HasProperty("_Glossiness")) m.SetFloat("_Glossiness", smoothness);
        if (m.HasProperty("_Metallic")) m.SetFloat("_Metallic", 0f);
        if (m.HasProperty("_SpecularHighlights")) m.SetFloat("_SpecularHighlights", 0f);
        if (m.HasProperty("_EnvironmentReflections")) m.SetFloat("_EnvironmentReflections", 0f);
        if (m.HasProperty("_GlossyReflections")) m.SetFloat("_GlossyReflections", 0f);
        m.EnableKeyword("_SPECULARHIGHLIGHTS_OFF");
        m.EnableKeyword("_ENVIRONMENTREFLECTIONS_OFF");
        m.EnableKeyword("_GLOSSYREFLECTIONS_OFF");
        if (texture != null)
        {
            m.mainTexture = texture;
            if (m.HasProperty("_BaseMap")) m.SetTexture("_BaseMap", texture);
        }
        EditorUtility.SetDirty(m);
        return m;
    }

    static Material Emissive(string name, Color color, float intensity)
    {
        var m = Mat(name, color, 0.2f);
        m.EnableKeyword("_EMISSION");
        m.SetColor("_EmissionColor", color * intensity);
        m.globalIlluminationFlags = MaterialGlobalIlluminationFlags.RealtimeEmissive;
        EditorUtility.SetDirty(m);
        return m;
    }

    static Material MakeGlass(string name)
    {
        var m = Mat(name, new Color(0.78f, 0.82f, 0.72f, 0.35f), 0.2f);
        if (m.HasProperty("_Surface"))
        {
            m.SetFloat("_Surface", 1f);
            m.SetFloat("_Blend", 0f);
            m.SetOverrideTag("RenderType", "Transparent");
            m.EnableKeyword("_SURFACE_TYPE_TRANSPARENT");
        }
        else
        {
            m.SetFloat("_Mode", 3f);
            m.EnableKeyword("_ALPHAPREMULTIPLY_ON");
        }
        m.SetFloat("_SrcBlend", (float)BlendMode.SrcAlpha);
        m.SetFloat("_DstBlend", (float)BlendMode.OneMinusSrcAlpha);
        m.SetFloat("_ZWrite", 0f);
        m.renderQueue = (int)RenderQueue.Transparent;
        EditorUtility.SetDirty(m);
        return m;
    }

    // =================================================================== Scene helpers

    static Transform Group(string name, Transform parent, Vector3 pos, float yaw = 0f)
    {
        var t = new GameObject(name).transform;
        t.SetParent(parent, false);
        t.localPosition = pos;
        t.localRotation = Quaternion.Euler(0, yaw, 0);
        return t;
    }

    static GameObject Prim(PrimitiveType type, string name, Transform parent, Vector3 pos, Vector3 scale, Material mat, Quaternion rot, bool collider = false)
    {
        if (type == PrimitiveType.Sphere)
        {
            var ball = MeshObj(name, parent, Lathe("lowSphere", LowSphereProfile, 10), mat, pos, rot, scale);
            if (collider) ball.AddComponent<SphereCollider>().radius = 0.5f;
            return ball;
        }
        var go = GameObject.CreatePrimitive(type);
        go.name = name;
        go.transform.SetParent(parent, false);
        go.transform.localPosition = pos;
        go.transform.localRotation = rot;
        go.transform.localScale = scale;
        go.GetComponent<Renderer>().sharedMaterial = mat;
        if (!collider) UnityEngine.Object.DestroyImmediate(go.GetComponent<Collider>());
        go.isStatic = true;
        return go;
    }

    static GameObject Box(string name, Transform parent, Vector3 pos, Vector3 size, Material mat, bool collider = false) =>
        Prim(PrimitiveType.Cube, name, parent, pos, size, mat, Quaternion.identity, collider);

    static GameObject Sphere(string name, Transform parent, Vector3 pos, float radius, Material mat) =>
        Prim(PrimitiveType.Sphere, name, parent, pos, Vector3.one * 2 * radius, mat, Quaternion.identity);

    static GameObject CylY(string name, Transform parent, Vector3 pos, float radius, float length, Material mat) =>
        Prim(PrimitiveType.Cylinder, name, parent, pos, new Vector3(2 * radius, length / 2, 2 * radius), mat, Quaternion.identity);

    static GameObject CylX(string name, Transform parent, Vector3 pos, float radius, float length, Material mat) =>
        Prim(PrimitiveType.Cylinder, name, parent, pos, new Vector3(2 * radius, length / 2, 2 * radius), mat, Quaternion.Euler(0, 0, 90));

    static GameObject CylZ(string name, Transform parent, Vector3 pos, float radius, float length, Material mat) =>
        Prim(PrimitiveType.Cylinder, name, parent, pos, new Vector3(2 * radius, length / 2, 2 * radius), mat, Quaternion.Euler(90, 0, 0));

    static GameObject MeshObj(string name, Transform parent, Mesh mesh, Material mat, Vector3 pos, Quaternion? rot = null, Vector3? scale = null)
    {
        var go = new GameObject(name);
        go.transform.SetParent(parent, false);
        go.transform.localPosition = pos;
        go.transform.localRotation = rot ?? Quaternion.identity;
        go.transform.localScale = scale ?? Vector3.one;
        go.AddComponent<MeshFilter>().sharedMesh = mesh;
        go.AddComponent<MeshRenderer>().sharedMaterial = mat;
        go.isStatic = true;
        return go;
    }

    static GameObject NoShadow(GameObject go)
    {
        go.GetComponent<Renderer>().shadowCastingMode = ShadowCastingMode.Off;
        return go;
    }

    static void NoShadows(Transform root)
    {
        foreach (var r in root.GetComponentsInChildren<Renderer>()) r.shadowCastingMode = ShadowCastingMode.Off;
    }

    static Vector2[] Corners(float x, float z) =>
        new[] { new Vector2(x, z), new Vector2(-x, z), new Vector2(x, -z), new Vector2(-x, -z) };
}
