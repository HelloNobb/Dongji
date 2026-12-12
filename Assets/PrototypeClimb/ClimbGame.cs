// PROTOTYPE - 버릴 코드. ClimbSim.cs의 곧은 길을 산에 나선으로 감아서 쿼터뷰로 보여 준다.
using System;
using System.Collections.Generic;
using UnityEngine;
using UnityEngine.InputSystem;

namespace SnowClimb
{
    public class ClimbGame : MonoBehaviour
    {
        enum Shape { Ball, Box, Cone }
        class View { public Transform root; public bool seen; }
        class Pop { public Vector2 pos; public string text; public Color color; public float age; }

        // 나선: 한 바퀴마다 길 폭 + 절벽 두께만큼 안쪽으로 들어간다.
        const float StartRadius = 130, Wall = 10, Shrink = (Sim.W + Wall) / (2 * Mathf.PI);
        const int ChunkRows = 12, Skirt = 5, WallSteps = 5, Tints = 24;

        static readonly Color White = new(.97f, .98f, 1f), Edge = new(.6f, .72f, .86f), Orange = new(1f, .5f, .08f), Red = new(.85f, .1f, .12f),
            Dark = new(.1f, .1f, .14f), Wood = new(.45f, .29f, .17f), Sky = new(.64f, .69f, .74f), Dusk = new(.38f, .43f, .52f), Flame = new(1f, .38f, .05f), Yellow = new(1f, .82f, .25f),
            Ice = new(.5f, .82f, 1f), Leaf = new(.16f, .26f, .26f);
        // 지형 색판: 눈, 눈2, (빈칸 3), 닳은 눈, 진흙, 양지, 바위, 바위2, 틈, 재. 그 뒤로 경사에 따른 농담이 이어진다.
        static readonly Color[] Palette =
        {
            new(.84f, .87f, .9f), new(.8f, .84f, .88f), new(.72f, .78f, .84f), new(.6f, .68f, .77f), new(.5f, .56f, .68f), new(.66f, .7f, .74f),
            new(.33f, .28f, .24f), new(.96f, .84f, .58f), new(.34f, .36f, .4f), new(.28f, .3f, .35f), new(.08f, .1f, .16f), new(.22f, .21f, .22f),
        };

        public Tuning tuning = new();
        public Camera cam;
        public Light sun;
        public Material litMaterial, glowMaterial, spriteMaterial;

        Sim sim;
        Transform world, hero, body, head, cape;
        Material terrain;
        Texture2D dot;
        Mesh[] meshes, chunks;
        bool[] stale;
        ParticleSystem puffs, wind;
        float windDebt;
        readonly Dictionary<(Color, bool), Material> mats = new();
        readonly Dictionary<object, View> views = new();
        readonly List<object> gone = new();
        readonly List<Transform> flames = new(), cargo = new(), bridges = new(), fires = new(), caveViews = new();
        readonly List<ItemKind> cargoKinds = new();
        readonly List<Pop> pops = new();
        readonly List<(float z, float grade)> signs = new();
        float shake, camZ, camX, heroHeight, tumble, spin; // tumble: 뒤로 구르는 연출의 세기, spin: 뒤집힌 각도
        Vector2 last;
        bool paused;

        Bot bot;
        string shotDir;
        int shotsTaken;

        void Start()
        {
            MakeShapes();
            var args = Environment.GetCommandLineArgs();
            int i = Array.IndexOf(args, "-shot");
            if (i >= 0) { bot = new Bot(); shotDir = args[i + 1]; }
            Restart();
        }

        void OnDestroy() { foreach (var m in mats.Values) Destroy(m); Destroy(terrain); }

        // ---------- 나선 좌표 ----------

        static float Turn(float z) => (StartRadius - Mathf.Sqrt(StartRadius * StartRadius - 2 * Shrink * z)) / Shrink;
        static float Along(float turn) => StartRadius * turn - Shrink * turn * turn / 2;
        static float Heading(float z) { float a = -Turn(z); return Mathf.Atan2(Mathf.Sin(a), -Mathf.Cos(a)) * Mathf.Rad2Deg; }
        static Quaternion Frame(float z) => Quaternion.Euler(0, Heading(z), 0); // 앞 = 길 방향, 오른쪽 = 산 쪽
        static Vector3 Map(float x, float z, float h)
        {
            // 길을 좌우로 굽이치게, 가로선은 물결치게 한다. 규칙 쪽 좌표는 곧은 그대로다.
            x += 2 * Mathf.Sin(z * .045f) + Mathf.Sin(z * .11f + 1);
            z += 1.6f * Mathf.Sin(x * .21f + z * .013f) + .6f * Mathf.Sin(x * .53f);
            float turn = Turn(z), r = StartRadius - Shrink * turn + Sim.W / 2f - x;
            return new Vector3(r * Mathf.Cos(-turn), h, r * Mathf.Sin(-turn));
        }
        Vector3 At(Vector2 p, float up) => Map(p.x, p.y, sim.Ground(p) + up);

        void Restart()
        {
            if (world) { world.gameObject.SetActive(false); Destroy(world.gameObject); foreach (var c in chunks) Destroy(c); }
            views.Clear(); flames.Clear(); cargo.Clear(); cargoKinds.Clear(); bridges.Clear(); fires.Clear(); caveViews.Clear(); pops.Clear(); signs.Clear();
            world = new GameObject("World").transform;
            sim = new Sim(tuning, bot != null ? 4 : Environment.TickCount);
            paused = false; shake = tumble = spin = 0; last = sim.pos;
            camZ = sim.pos.y; camX = sim.pos.x; heroHeight = sim.Ground(sim.pos);

            cam.orthographic = true; cam.nearClipPlane = .3f; cam.farClipPlane = 170;
            cam.clearFlags = CameraClearFlags.SolidColor;
            RenderSettings.ambientMode = UnityEngine.Rendering.AmbientMode.Flat;
            RenderSettings.fog = true; RenderSettings.fogMode = FogMode.Linear;

            chunks = new Mesh[Mathf.CeilToInt(sim.D / (float)ChunkRows)];
            stale = new bool[chunks.Length];
            for (int i = 0; i < chunks.Length; i++)
            {
                var g = new GameObject("Chunk", typeof(MeshFilter), typeof(MeshRenderer));
                g.transform.SetParent(world, false);
                g.GetComponent<MeshFilter>().sharedMesh = chunks[i] = new Mesh { indexFormat = UnityEngine.Rendering.IndexFormat.UInt32 };
                g.GetComponent<MeshRenderer>().sharedMaterial = terrain;
                Build(i);
            }
            MakeWorld();
            MakeHero();
            Draw(0);
        }

        void Update()
        {
            var k = Keyboard.current; var m = Mouse.current;
            var c = new Controls();
            if (bot != null) c = bot.Play(sim, Mathf.Min(Time.deltaTime, .05f));
            else if (k != null)
            {
                if (k.rKey.wasPressedThisFrame) { Restart(); return; }
                if (k.escapeKey.wasPressedThisFrame) paused = !paused;
                c.move = new Vector2((k.dKey.isPressed ? 1 : 0) - (k.aKey.isPressed ? 1 : 0), (k.wKey.isPressed ? 1 : 0) - (k.sKey.isPressed ? 1 : 0));
                c.use = k.eKey.wasPressedThisFrame; c.drop = k.qKey.wasPressedThisFrame;
                if (m != null)
                {
                    c.fire = m.leftButton.isPressed; c.carrot = m.rightButton.wasPressedThisFrame;
                    var ray = cam.ScreenPointToRay(m.position.ReadValue());
                    var d = ray.GetPoint((hero.position.y + .5f - ray.origin.y) / ray.direction.y) - hero.position;
                    var local = Quaternion.Inverse(Frame(sim.pos.y)) * d;
                    c.aim = sim.pos + new Vector2(local.x, local.z);
                }
            }
            float dt = paused ? 0 : Mathf.Min(Time.deltaTime, .05f);
            if (!paused) { sim.Step(dt, c); ShowFx(); }
            Draw(dt);

            if (shotDir == null) return;
            if (shotsTaken < 24 && sim.time > 4 + shotsTaken * 11 || sim.over && shotsTaken < 100)
            {
                ScreenCapture.CaptureScreenshot($"{shotDir}/climb_{(sim.over ? "end" : shotsTaken.ToString("00"))}.png");
                shotsTaken = sim.over ? 100 : shotsTaken + 1;
                if (sim.over) Invoke(nameof(Quit), 1);
            }
        }
        void Quit() => Application.Quit();

        // ---------- 도형 ----------

        void MakeShapes()
        {
            const int n = 64;
            dot = new Texture2D(n, n, TextureFormat.RGBA32, false) { wrapMode = TextureWrapMode.Clamp };
            for (int y = 0; y < n; y++)
                for (int x = 0; x < n; x++)
                    dot.SetPixel(x, y, new Color(1, 1, 1, Mathf.Clamp01(n / 2f - new Vector2(x + .5f - n / 2f, y + .5f - n / 2f).magnitude)));
            dot.Apply();
            var colors = new Texture2D(Palette.Length + Tints, 1, TextureFormat.RGBA32, false) { filterMode = FilterMode.Point, wrapMode = TextureWrapMode.Clamp };
            colors.SetPixels(0, 0, Palette.Length, 1, Palette);
            for (int i = 0; i < Tints; i++) colors.SetPixel(Palette.Length + i, 0, Color.Lerp(Palette[0], new Color(.43f, .5f, .64f), i / (Tints - 1f)));
            colors.Apply();
            terrain = new Material(litMaterial) { mainTexture = colors, color = Color.white };

            Mesh Primitive(PrimitiveType p)
            {
                var g = GameObject.CreatePrimitive(p);
                var m = g.GetComponent<MeshFilter>().sharedMesh;
                DestroyImmediate(g);
                return m;
            }
            var v = new List<Vector3>(); var tri = new List<int>();
            for (int i = 0; i < 9; i++)
            {
                Vector3 P(int j) { float a = j * Mathf.PI * 2 / 9; return new Vector3(-.5f, Mathf.Cos(a) * .5f, Mathf.Sin(a) * .5f); }
                int b = v.Count;
                v.AddRange(new[] { new Vector3(.5f, 0, 0), P(i), P(i + 1), new Vector3(-.5f, 0, 0), P(i + 1), P(i) });
                for (int j = 0; j < 6; j++) tri.Add(b + j);
            }
            var cone = new Mesh { name = "Cone" }; // 꼭짓점이 +x
            cone.SetVertices(v); cone.SetTriangles(tri, 0); cone.RecalculateNormals();
            meshes = new[] { Primitive(PrimitiveType.Sphere), Primitive(PrimitiveType.Cube), cone };
        }

        Transform Part(Shape shape, Transform parent, Vector3 pos, Vector3 scale, Color color, Vector3 euler = default, bool glow = false)
        {
            var g = new GameObject(shape.ToString(), typeof(MeshFilter), typeof(MeshRenderer));
            g.transform.SetParent(parent, false);
            g.transform.localPosition = pos; g.transform.localScale = scale; g.transform.localRotation = Quaternion.Euler(euler);
            g.GetComponent<MeshFilter>().sharedMesh = meshes[(int)shape];
            if (!mats.TryGetValue((color, glow), out var m)) mats[(color, glow)] = m = new Material(glow ? glowMaterial : litMaterial) { color = color };
            var r = g.GetComponent<MeshRenderer>();
            r.sharedMaterial = m;
            if (glow) r.shadowCastingMode = UnityEngine.Rendering.ShadowCastingMode.Off;
            return g.transform;
        }

        Transform Group(string name, Vector2 p, float up = 0)
        {
            var t = new GameObject(name).transform;
            t.SetParent(world, false);
            t.SetPositionAndRotation(Map(p.x, p.y, sim.Rock(p.x, p.y) + up), Frame(p.y));
            return t;
        }

        // ---------- 지형 ----------

        // ix: 0..W 길, W..W+Wall 산 쪽 절벽(위층 길 바깥 모서리까지 오른다), 음수는 첫 바퀴의 바깥 비탈
        Vector3 Vertex(int ix, int z)
        {
            if (ix >= 0 && ix <= Sim.W)
            {
                bool gap = sim.GapAt(z) != null;
                return Map(ix, z, gap ? sim.Rock(ix, z) - 9 : sim.Rock(ix, z) + sim.snow[sim.Tile(new Vector2(ix, z))] * .45f);
            }
            float jag = Mathf.PerlinNoise(ix * .7f + 9, z * .12f);
            if (ix < 0) return Map(ix * 2.6f, z, sim.Rock(0, z) + ix * 3.2f - jag * 2);
            // 절벽: 이 길의 안쪽 가장자리에서 위층 길의 바깥 가장자리까지 잇는다
            float f = (ix - Sim.W) / (float)WallSteps, up = Along(Turn(z) + 2 * Mathf.PI);
            Vector3 low = Map(Sim.W, z, sim.Rock(Sim.W, z)), high = up < sim.D - 1 ? Map(0, up, sim.Rock(0, up)) : Map(Sim.W + Wall, z, Mathf.Max(low.y, sim.Rock(0, sim.D - 1)));
            var p = Vector3.Lerp(low, high, f);
            p.y = Mathf.Lerp(low.y, high.y, f >= 1 ? 1 : Mathf.Clamp01(Mathf.SmoothStep(0, 1, f * .8f + .1f) + (jag - .5f) * .3f));
            return p;
        }

        int ColorOf(int ix, int z)
        {
            if (ix == Sim.W + WallSteps - 1 || ix == -1) return 1; // 절벽 어깨에는 눈이 얹힌다
            if (ix < 0 || ix >= Sim.W) return Mathf.PerlinNoise(ix * .35f, z * .06f + 50) > .5f ? 9 : 8;
            var p = new Vector2(ix + .5f, z + .5f);
            int i = z * Sim.W + ix;
            if (sim.GapAt(p.y) != null) return 10;
            foreach (var b in sim.barriers) if (!b.gap && p.y > b.z0 && p.y < b.z1) return 11;
            foreach (var w in sim.warms) if ((w.pos - p).magnitude < w.radius) return w.sun ? 7 : 11;
            if (sim.mud[i]) return 6;
            if (sim.snow[i] <= .1f) return 5;
            float mottle = Mathf.PerlinNoise(ix * .3f, z * .3f) * 3 + (ix * 7 + z * 13) % 3 * .5f;
            return Palette.Length + Mathf.Clamp((int)(sim.grade[z] / .8f * (Tints - 4) + mottle), 0, Tints - 1);
        }

        void Build(int chunk)
        {
            // 이웃 칸까지 미리 구해 두고 매끈한 법선을 만든다
            int from = chunk * ChunkRows, to = Mathf.Min(sim.D - 1, from + ChunkRows), cols = Skirt + Sim.W + WallSteps + 1;
            var grid = new Vector3[cols, to - from + 3];
            for (int z = from - 1; z <= to + 1; z++)
                for (int x = 0; x < cols; x++) grid[x, z - from + 1] = Vertex(x - Skirt, Mathf.Clamp(z, 0, sim.D - 1));

            var v = new List<Vector3>(); var normals = new List<Vector3>(); var uv = new List<Vector2>(); var tri = new List<int>();
            Vector3 Normal(int x, int z)
            {
                var n = Vector3.Cross(grid[x, z + 1] - grid[x, z - 1], grid[Mathf.Min(cols - 1, x + 1), z] - grid[Mathf.Max(0, x - 1), z]);
                return (n.y < 0 ? -n : n).normalized;
            }
            void Tri(Vector3 a, Vector3 b, Vector3 c, Vector3 na, Vector3 nb, Vector3 nc, int color)
            {
                if (Vector3.Cross(b - a, c - a).y < 0) { (b, c) = (c, b); (nb, nc) = (nc, nb); } // 모든 면이 위를 본다
                for (int i = 0; i < 3; i++) { tri.Add(v.Count + i); uv.Add(new Vector2((color + .5f) / (Palette.Length + Tints), .5f)); }
                v.Add(a); v.Add(b); v.Add(c); normals.Add(na); normals.Add(nb); normals.Add(nc);
            }
            for (int z = from; z < to; z++)
            {
                int j = z - from + 1;
                for (int x = Turn(z) < 2 * Mathf.PI ? 0 : Skirt; x < cols - 1; x++)
                {
                    Vector3 a = grid[x, j], b = grid[x + 1, j], c = grid[x, j + 1], d = grid[x + 1, j + 1];
                    Vector3 na = Normal(x, j), nb = Normal(x + 1, j), nc = Normal(x, j + 1), nd = Normal(x + 1, j + 1);
                    int color = ColorOf(x - Skirt, z);
                    Tri(a, b, c, na, nb, nc, color); Tri(b, d, c, nb, nd, nc, color);
                }
                if (Along(Turn(z) + 2 * Mathf.PI) > sim.D - 2) // 마지막 바퀴 안쪽은 봉우리
                {
                    Vector3 a = grid[cols - 1, j], b = grid[cols - 1, j + 1], top = new Vector3(0, sim.Rock(0, sim.D - 1) + 16, 0);
                    var n = Vector3.Cross(b - a, top - a).normalized; if (n.y < 0) n = -n;
                    Tri(a, b, top, n, n, n, z / 4 % 4 == 0 ? 8 : 0);
                }
            }
            var m = chunks[chunk];
            m.Clear();
            m.SetVertices(v); m.SetNormals(normals); m.SetUVs(0, uv); m.SetTriangles(tri, 0); m.RecalculateBounds();
            stale[chunk] = false;
        }

        void MakeWorld()
        {
            Part(Shape.Box, world, new Vector3(0, -20, 0), new Vector3(700, 1, 700), new Color(.7f, .75f, .8f));
            foreach (var s in sim.sections) foreach (var (z, half, g) in s.climbs) signs.Add((z - half * .7f, g));
            foreach (var (z, _) in signs)
            {
                var post = Group("Sign", new Vector2(.8f, z));
                Part(Shape.Box, post, new Vector3(0, .9f, 0), new Vector3(.14f, 1.8f, .14f), Wood);
                Part(Shape.Box, post, new Vector3(0, 1.6f, 0), new Vector3(1.2f, .6f, .1f), Wood);
            }
            foreach (var q in sim.trees)
            {
                var tree = Group("Tree", new Vector2(q.x, q.y));
                for (int j = 0; j < 3; j++)
                    Part(Shape.Cone, tree, new Vector3(0, 1 + j * .8f, 0), new Vector3(1.4f, 2 - j * .5f, 2 - j * .5f), j == 2 ? White : Leaf, new Vector3(0, 0, 90));
            }
            foreach (var w in sim.warms)
            {
                var t = Group(w.sun ? "Sunny Spot" : "Campfire", w.pos, .3f);
                if (w.sun)
                {
                    for (int j = 0; j < 7; j++)
                        Part(Shape.Ball, t, new Vector3(Mathf.Cos(j * .9f) * 2.4f, .15f, Mathf.Sin(j * .9f) * 2.4f), Vector3.one * .28f, j % 2 == 0 ? Yellow : Orange);
                    continue;
                }
                for (int j = 0; j < 3; j++) Part(Shape.Box, t, new Vector3(0, .15f, 0), new Vector3(1.5f, .25f, .25f), Wood, new Vector3(0, j * 60, 0));
                flames.Add(Part(Shape.Cone, t, new Vector3(0, .8f, 0), new Vector3(1.3f, .9f, .9f), Flame, new Vector3(0, 0, 90), true));
                flames.Add(Part(Shape.Cone, t, new Vector3(-.15f, .6f, -.25f), new Vector3(.8f, .6f, .6f), Yellow, new Vector3(0, 0, 90), true));
                Glow(t, new Vector3(0, 2, 0), 11);
            }
            foreach (var b in sim.barriers)
            {
                var t = Group(b.gap ? "Bridge" : "Fire", new Vector2(b.gap ? Sim.W / 2f : 0, (b.z0 + b.z1) / 2));
                if (b.gap)
                    for (int j = -3; j <= 3; j++) Part(Shape.Box, t, new Vector3(0, .15f, j * .62f), new Vector3(2.8f, .2f, .5f), Wood);
                else
                {
                    for (int j = 6; j < Sim.W; j += 12) Glow(t, new Vector3(j, 2.5f, -1), 12);
                    for (int j = 0; j < Sim.W * 5 / 3; j++)
                    {
                        var p = new Vector2(j * .6f + .2f, b.z0 + .5f + j * 37 % 20 * .1f);
                        var f = Part(Shape.Cone, t, Vector3.zero, new Vector3(1.6f + j * 13 % 7 * .2f, 1, 1), j % 3 == 0 ? Yellow : Flame, new Vector3(0, 0, 90), true);
                        f.position = Map(p.x, p.y, sim.Rock(p.x, p.y) + .8f);
                        flames.Add(f);
                    }
                }
                (b.gap ? bridges : fires).Add(t);
                t.gameObject.SetActive(!b.gap);
            }
            foreach (var c in sim.caves)
                foreach (var p in new[] { c.mouth, c.exit })
                {
                    var t = Group("Cave", new Vector2(Sim.W - .1f, p.y));
                    Part(Shape.Ball, t, new Vector3(0, .9f, 0), new Vector3(1.6f, 3.2f, 3), Edge);
                    Part(Shape.Ball, t, new Vector3(-.35f, .8f, 0), new Vector3(1.4f, 2.6f, 2.3f), Dark);
                    foreach (float z in new[] { -.35f, .35f }) Part(Shape.Box, t, new Vector3(-1.1f, 1.1f, z), new Vector3(.1f, 2.4f, .1f), Yellow);
                    for (int j = 0; j < 5; j++) Part(Shape.Box, t, new Vector3(-1.1f, .3f + j * .45f, 0), new Vector3(.1f, .1f, .7f), Yellow);
                    caveViews.Add(t);
                }
            var flag = Group("Summit", sim.Flag);
            Part(Shape.Box, flag, new Vector3(0, 2.5f, 0), new Vector3(.16f, 5, .16f), Wood);
            Part(Shape.Box, flag, new Vector3(1, 4.3f, 0), new Vector3(2, 1.2f, .08f), Red);

            puffs = Particles("Puffs", 1); wind = Particles("Blowing Snow", .05f);
        }

        void Glow(Transform parent, Vector3 pos, float range)
        {
            var l = new GameObject("Glow", typeof(Light)).GetComponent<Light>();
            l.transform.SetParent(parent, false); l.transform.localPosition = pos;
            l.type = LightType.Point; l.range = range; l.intensity = 14; l.color = new Color(1f, .55f, .22f);
        }

        ParticleSystem Particles(string name, float gravity)
        {
            var go = new GameObject(name);
            go.SetActive(false);
            go.transform.SetParent(world, false);
            var ps = go.AddComponent<ParticleSystem>();
            var main = ps.main;
            main.simulationSpace = ParticleSystemSimulationSpace.World; main.gravityModifier = gravity; main.maxParticles = 2500;
            var em = ps.emission; em.enabled = false;
            if (!mats.TryGetValue((Color.clear, true), out var pm)) mats[(Color.clear, true)] = pm = new Material(spriteMaterial) { mainTexture = dot };
            go.GetComponent<ParticleSystemRenderer>().sharedMaterial = pm;
            go.SetActive(true);
            return ps;
        }

        void MakeHero()
        {
            hero = new GameObject("Hero").transform; hero.SetParent(world, false);
            body = new GameObject("Body").transform; body.SetParent(hero, false);
            Part(Shape.Ball, body, Vector3.zero, Vector3.one, White);
            foreach (var d in new[] { Vector3.right, Vector3.up, Vector3.left, Vector3.down, new Vector3(.5f, .5f, .7f), new Vector3(-.5f, -.5f, -.7f) })
                Part(Shape.Ball, body, d.normalized * .47f, Vector3.one * .12f, Edge);
            head = new GameObject("Head").transform; head.SetParent(hero, false);
            Part(Shape.Ball, head, Vector3.zero, Vector3.one * .68f, White);
            foreach (float z in new[] { .15f, -.15f }) Part(Shape.Ball, head, new Vector3(.26f, .12f, z), Vector3.one * .1f, Dark);
            Part(Shape.Cone, head, new Vector3(.52f, -.02f, 0), new Vector3(.6f, .19f, .19f), Orange);
            Part(Shape.Box, head, new Vector3(0, -.28f, 0), new Vector3(.58f, .14f, .58f), Red);
            cape = new GameObject("Cape").transform; cape.SetParent(hero, false);
            Part(Shape.Cone, cape, new Vector3(-.18f, -.48f, 0), new Vector3(1.15f, .75f, 1.15f), Red, new Vector3(0, 0, 70));
        }

        void ItemParts(ItemKind k, Transform t)
        {
            if (k == ItemKind.Branch)
            {
                Part(Shape.Box, t, Vector3.zero, new Vector3(.14f, 1.5f, .14f), Wood);
                Part(Shape.Box, t, new Vector3(.2f, .35f, 0), new Vector3(.1f, .6f, .1f), Wood, new Vector3(0, 0, -45));
            }
            else if (k == ItemKind.Ice) Part(Shape.Box, t, Vector3.zero, new Vector3(.6f, .7f, .6f), Ice, new Vector3(20, 30, 15));
            else
            {
                Part(Shape.Cone, t, Vector3.zero, new Vector3(.9f, .34f, .34f), Orange, new Vector3(0, 0, -90));
                Part(Shape.Ball, t, new Vector3(0, .52f, 0), new Vector3(.28f, .32f, .28f), new Color(.25f, .65f, .25f));
            }
        }

        void FoeParts(FoeKind k, Transform t)
        {
            if (k == FoeKind.Rabbit)
            {
                var fur = new Color(.62f, .48f, .38f);
                Part(Shape.Ball, t, new Vector3(0, .4f, 0), new Vector3(1, .75f, .7f), fur);
                Part(Shape.Ball, t, new Vector3(.48f, .72f, 0), Vector3.one * .55f, fur);
                foreach (float z in new[] { .14f, -.14f })
                {
                    Part(Shape.Ball, t, new Vector3(.36f, 1.15f, z), new Vector3(.16f, .65f, .16f), fur, new Vector3(0, 0, 12));
                    Part(Shape.Ball, t, new Vector3(.68f, .78f, z * 1.2f), Vector3.one * .12f, Red);
                }
                Part(Shape.Ball, t, new Vector3(-.5f, .5f, 0), Vector3.one * .26f, White);
                return;
            }
            Part(Shape.Ball, t, new Vector3(0, .5f, 0), Vector3.one, Flame, default, true);
            Part(Shape.Cone, t, new Vector3(-.08f, 1.15f, 0), new Vector3(.8f, .7f, .7f), Flame, new Vector3(0, 0, 100), true);
            Part(Shape.Ball, t, new Vector3(.14f, .42f, 0), Vector3.one * .8f, Yellow, default, true);
            foreach (float z in new[] { .18f, -.18f }) Part(Shape.Ball, t, new Vector3(.5f, .55f, z), Vector3.one * .14f, Dark);
        }

        // ---------- 매 프레임 ----------

        static Quaternion Facing(Vector2 p, Vector2 face) => Frame(p.y) * Quaternion.Euler(0, -Mathf.Atan2(face.y, face.x) * Mathf.Rad2Deg, 0);

        View Show(object key, Vector2 p, float up, Vector2 face, Action<Transform> make)
        {
            if (!views.TryGetValue(key, out var v))
            {
                views[key] = v = new View { root = Group("Thing", p) };
                make(v.root);
            }
            v.seen = true;
            v.root.SetPositionAndRotation(At(p, up), Facing(p, face));
            return v;
        }

        void Draw(float dt)
        {
            foreach (int i in sim.dirty)
            {
                int row = i / Sim.W;
                stale[row / ChunkRows] = true;
                if (row % ChunkRows == 0 && row > 0) stale[row / ChunkRows - 1] = true;
            }
            sim.dirty.Clear();
            int near = Mathf.Clamp((int)sim.pos.y / ChunkRows, 0, chunks.Length - 1), budget = 3;
            for (int d = 0; d < chunks.Length && budget > 0; d++)
                foreach (int c in new[] { near + d, near - d })
                    if (c >= 0 && c < chunks.Length && stale[c]) { Build(c); budget--; }

            foreach (var v in views.Values) v.seen = false;
            foreach (var it in sim.items) Show(it, it.pos, .8f + Mathf.Sin(sim.time * 3 + it.pos.x) * .1f, Vector2.right, t => ItemParts(it.kind, t));
            foreach (var b in sim.baits) Show(b, b.pos, .4f, Vector2.right, t => ItemParts(ItemKind.Carrot, t));
            foreach (var s in sim.shots) Show(s, s.pos, .8f, s.dir, t => Part(Shape.Ball, t, Vector3.zero, Vector3.one * .4f, White));
            foreach (var f in sim.foes)
                Show(f, f.pos, f.eating ? Mathf.Abs(Mathf.Sin(sim.time * 20)) * .12f : Mathf.Abs(Mathf.Sin(f.hop / .6f * Mathf.PI)) * .7f, f.face, t => FoeParts(f.kind, t));
            gone.Clear();
            foreach (var p in views) if (!p.Value.seen) gone.Add(p.Key);
            foreach (var g in gone) { Destroy(views[g].root.gameObject); views.Remove(g); }

            for (int i = 0; i < flames.Count; i++)
            {
                var s = flames[i].localScale;
                s.x = (1.3f + i * 13 % 7 * .15f) * (1 + .25f * Mathf.Sin(sim.time * 9 + i * 1.7f));
                flames[i].localScale = s;
            }
            int gi = 0, fi = 0;
            foreach (var b in sim.barriers)
                if (b.gap)
                {
                    var t = bridges[gi++];
                    if (b.done && !t.gameObject.activeSelf) { t.gameObject.SetActive(true); t.position = Map(b.bridgeX, (b.z0 + b.z1) / 2, sim.Rock(b.bridgeX, b.z0)); }
                }
                else fires[fi++].gameObject.SetActive(!b.done);
            for (int i = 0; i < caveViews.Count; i++) caveViews[i].gameObject.SetActive(sim.caves[i / 2].found);

            DrawHero(dt);

            float follow = dt == 0 ? 1 : 1 - Mathf.Exp(-6 * dt);
            shake = Mathf.Max(0, shake - dt * 2.5f);
            // 뒤로 구르면 물러나서 떨어지는 쪽을 미리 보여 준다
            tumble = Mathf.MoveTowards(tumble, sim.Sliding ? 1 : 0, dt * (sim.Sliding ? 3 : 1.2f));
            if (sim.Sliding) shake = Mathf.Max(shake, .22f);
            camZ = Mathf.Lerp(camZ, sim.pos.y + Mathf.Lerp(2, -5, tumble), follow); camX = Mathf.Lerp(camX, Mathf.Lerp(sim.pos.x, Sim.W / 2f, .4f), follow);
            float yaw = Heading(camZ) + 25;
            var rot = Quaternion.Euler(38, yaw, 0);
            cam.orthographicSize = 10.5f + sim.Radius + Mathf.SmoothStep(0, 4.5f, tumble);
            cam.transform.SetPositionAndRotation(Map(camX, camZ, heroHeight + 1) - rot * Vector3.forward * 34 + (Vector3)UnityEngine.Random.insideUnitCircle * shake * .4f, rot);
            sun.transform.rotation = Quaternion.Euler(27, yaw + 62, 0); // 낮은 해. 산을 돌아도 명암이 같게 카메라를 따라 돈다

            // 오를수록 어두워지고 눈보라가 시야를 좁힌다
            float storm = Mathf.Clamp01(sim.pos.y / sim.D);
            cam.backgroundColor = RenderSettings.fogColor = Color.Lerp(Sky, Dusk, storm);
            RenderSettings.ambientLight = Color.Lerp(new Color(.4f, .46f, .56f), new Color(.24f, .29f, .4f), storm);
            sun.intensity = Mathf.Lerp(1.15f, .45f, storm); sun.color = Color.Lerp(new Color(1f, .9f, .76f), new Color(.75f, .8f, 1f), storm);
            RenderSettings.fogStartDistance = Mathf.Lerp(36, 30, storm); RenderSettings.fogEndDistance = Mathf.Lerp(66, 52, storm);
            var gust = cam.transform.right * Mathf.Lerp(-7, -17, storm) - Vector3.up * 2.5f;
            for (windDebt += dt * Mathf.Lerp(60, 330, storm); windDebt > 1; windDebt--)
                wind.Emit(new ParticleSystem.EmitParams
                {
                    position = cam.transform.position + cam.transform.forward * UnityEngine.Random.Range(14, 40) + cam.transform.right * UnityEngine.Random.Range(-14, 34) + cam.transform.up * UnityEngine.Random.Range(-12, 16),
                    velocity = gust * UnityEngine.Random.Range(.7f, 1.3f), startSize = UnityEngine.Random.Range(.05f, .14f), startLifetime = 2.2f, startColor = new Color(1, 1, 1, .75f),
                }, 1);
        }

        void DrawHero(float dt)
        {
            float moved = (sim.pos - last).magnitude * (sim.Sliding ? -1 : 1), r = sim.Radius;
            if (Mathf.Abs(moved) > 4) moved = 0;
            last = sim.pos;
            heroHeight = Mathf.Lerp(heroHeight, sim.Ground(sim.pos), dt == 0 ? 1 : 1 - Mathf.Exp(-14 * dt));
            hero.gameObject.SetActive(sim.climb <= 0 && sim.body > 0);
            hero.SetPositionAndRotation(Map(sim.pos.x, sim.pos.y, heroHeight), Quaternion.Slerp(hero.rotation, Facing(sim.pos, sim.face), dt == 0 ? 1 : 1 - Mathf.Exp(-14 * dt)));
            body.localPosition = new Vector3(0, r, 0);
            body.localScale = Vector3.one * r * 2;
            body.Rotate(0, 0, -moved / r * Mathf.Rad2Deg, Space.Self);
            // 미끄러지면 머리와 망토까지 통째로 뒤집히며 구르고, 멈추면 다시 일어선다
            if (sim.Sliding) spin += Mathf.Abs(moved) / r * Mathf.Rad2Deg;
            else spin = Mathf.MoveTowards(Mathf.Repeat(spin, 360), Mathf.Repeat(spin, 360) > 180 ? 360 : 0, 420 * dt);
            var flip = Quaternion.Euler(0, 0, spin);
            var center = new Vector3(0, r, 0);
            head.localPosition = center + flip * new Vector3(0, r + .22f, 0);
            head.localRotation = flip;
            cape.localPosition = center + flip * new Vector3(-r * .55f, r + .1f, 0);
            cape.localScale = Vector3.one * (.7f + r * .8f);
            cape.localRotation = flip * Quaternion.Euler(0, 0, (moved > 0 ? -22 : 0) + Mathf.Sin(sim.time * 9) * 5);

            // 품은 물건은 몸에 박혀서 함께 구른다
            bool same = cargoKinds.Count == sim.held.Count;
            for (int i = 0; same && i < cargoKinds.Count; i++) same = cargoKinds[i] == sim.held[i];
            if (!same)
            {
                foreach (var c in cargo) Destroy(c.gameObject);
                cargo.Clear(); cargoKinds.Clear(); cargoKinds.AddRange(sim.held);
                foreach (var k in sim.held)
                {
                    var c = new GameObject("Cargo").transform;
                    c.SetParent(hero, false);
                    ItemParts(k, c);
                    cargo.Add(c);
                }
            }
            for (int i = 0; i < cargo.Count; i++)
            {
                float y = 1 - (i + .5f) * 2 / Mathf.Max(6, cargo.Count), a = i * 2.4f, flat = Mathf.Sqrt(1 - y * y);
                cargo[i].position = body.TransformPoint(new Vector3(flat * Mathf.Cos(a), flat * Mathf.Sin(a), y) * .55f);
                cargo[i].rotation = Quaternion.FromToRotation(Vector3.up, cargo[i].position - body.position);
            }
        }

        void Puff(Vector3 p, Vector3 v, float size, float life, Color c) =>
            puffs.Emit(new ParticleSystem.EmitParams { position = p, velocity = v, startSize = size, startLifetime = life, startColor = c }, 1);

        void ShowFx()
        {
            foreach (var f in sim.fx)
            {
                if (f.text != null) pops.Add(new Pop { pos = f.pos, text = f.text, color = f.color });
                if (f.hurt) shake = 1;
                if (f.text != null && !f.hurt) continue;
                for (int i = 0; i < 10; i++) Puff(At(f.pos, .8f), UnityEngine.Random.insideUnitSphere * 3 + Vector3.up * 2.5f, UnityEngine.Random.Range(.12f, .3f), .6f, f.hurt ? White : f.color);
            }
            if ((sim.pos - last).sqrMagnitude > .0001f && UnityEngine.Random.value < (sim.Sliding ? 1 : .35f))
                Puff(hero.position + Vector3.up * .2f, UnityEngine.Random.insideUnitSphere * 1.5f + Vector3.up * 2, sim.Sliding ? .4f : .2f, .5f, White);
            if (sim.Sliding) // 지나간 자리에 눈보라가 크게 인다
                for (int i = 0; i < 4; i++)
                    Puff(hero.position + UnityEngine.Random.insideUnitSphere * sim.Radius, Frame(sim.pos.y) * new Vector3(UnityEngine.Random.Range(-3f, 3f), UnityEngine.Random.Range(2f, 5f), UnityEngine.Random.Range(0f, 3f)), UnityEngine.Random.Range(.25f, .6f), .8f, White);
            if (sim.warming && UnityEngine.Random.value < .4f)
                Puff(hero.position + UnityEngine.Random.insideUnitSphere * sim.Radius + Vector3.up * sim.Radius, Vector3.down, .16f, .5f, Ice);
        }

        // ---------- HUD ----------

        void OnGUI()
        {
            float u = Screen.height / 720f, W = Screen.width / u, H = 720;
            GUI.matrix = Matrix4x4.Scale(new Vector3(u, u, 1));
            var white = Color.white;

            void Fill(Rect r, Color c) { GUI.color = c; GUI.DrawTexture(r, Texture2D.whiteTexture); GUI.color = white; }
            void Text(Rect r, string s, int size, Color c, TextAnchor anchor = TextAnchor.MiddleLeft, bool plate = true)
            {
                var st = new GUIStyle(GUI.skin.label) { fontSize = size, fontStyle = FontStyle.Bold, alignment = anchor, wordWrap = false, clipping = TextClipping.Overflow };
                var box = st.CalcSize(new GUIContent(s));
                float left = anchor == TextAnchor.MiddleLeft ? r.x : anchor == TextAnchor.MiddleRight ? r.xMax - box.x : r.center.x - box.x / 2;
                if (plate) Fill(new Rect(left - 6, r.center.y - size * .75f, box.x + 12, size * 1.5f), new Color(.05f, .08f, .16f, c.a * .72f));
                st.normal.textColor = c;
                GUI.Label(r, s, st);
            }
            void Tag(Vector2 p, float up, string s, int size, Color c)
            {
                if ((p - sim.pos).magnitude > 17) return; // 가까이 가야 보인다
                var q = cam.WorldToScreenPoint(Map(p.x, p.y, sim.Rock(p.x, p.y) + up));
                Text(new Rect(q.x / u - 200, H - q.y / u - 14, 400, 28), s, size, c, TextAnchor.MiddleCenter);
            }

            foreach (var (z, g) in signs)
            {
                if (z < sim.pos.y - 2) continue; // 다음 표지 하나만 보인다
                bool heavy = sim.Weight > sim.LimitOf(g);
                Tag(new Vector2(Mathf.Clamp(sim.pos.x, 3, Sim.W - 3), z + 1), 2.6f, $"앞 경사 {Mathf.Atan(g) * Mathf.Rad2Deg:0}°  허용 무게 {sim.LimitOf(g):0.0}", 14, heavy ? new Color(1f, .45f, .4f) : new Color(.6f, 1f, .7f));
                break;
            }
            foreach (var w in sim.warms) Tag(w.pos, 2.4f, w.sun ? "양지: 천천히 녹는다" : "모닥불: 빨리 녹는다", 13, new Color(1f, .85f, .5f));
            foreach (var b in sim.barriers)
                if (!b.done) Tag(new Vector2(Mathf.Clamp(sim.pos.x, 5, Sim.W - 5), b.z0), 2.8f, $"{(b.gap ? "갈라진 틈" : "불길")}  {Sim.Name(b.Needs)} {sim.Count(b.Needs)}/{b.need}" + (sim.Near() == b ? (b.gap ? "  [E] 다리 놓기" + (sim.BodyCost(b) > 0 ? $" (모자란 만큼 몸 -{sim.BodyCost(b):0})" : "") : "  [E] 불 끄기") : ""), sim.Near() == b ? 18 : 14, sim.Near() == b ? Color.yellow : white);
            if (sim.NearCave(out _) is { } cave && sim.climb <= 0)
                Tag(sim.pos, 4, sim.body > tuning.caveMaxBody ? $"동굴이 좁다: 몸 {tuning.caveMaxBody:0} 이하만" : "[E] 사다리 타기", 18, Color.yellow);
            Tag(sim.Flag, 6, "정상", 18, Color.yellow);

            for (int i = pops.Count - 1; i >= 0; i--)
            {
                var p = pops[i];
                if (Event.current.type == EventType.Repaint) p.age += Time.deltaTime;
                if (p.age > 1.4f) { pops.RemoveAt(i); continue; }
                Tag(p.pos, 2.6f + p.age * 1.2f, p.text, 18, new Color(p.color.r, p.color.g, p.color.b, Mathf.Min(1, 1.4f - p.age)));
            }

            // 무게 막대: 몸 + 짐, 그리고 다음 비탈의 허용 무게
            var sec = sim.SectionAt(sim.pos.y);
            float scale = 360 / 36f, load = sim.Weight - sim.body;
            Fill(new Rect(20, 18, 360, 28), new Color(.05f, .08f, .16f, .85f));
            Fill(new Rect(20, 18, sim.body * scale, 28), sim.body < 4 ? Red : new Color(.06f, .25f, .65f));
            Fill(new Rect(20 + sim.body * scale, 18, Mathf.Min(load, 36 - sim.body) * scale, 28), new Color(.4f, .2f, .07f));
            Text(new Rect(28, 18, 340, 28), $"무게 {sim.Weight:0.0}  =  몸(HP) {sim.body:0.0} + 짐 {load:0.0}", 15, white, TextAnchor.MiddleLeft, false);
            if (sec != null)
            {
                bool heavy = sim.Weight > sec.minLimit;
                Fill(new Rect(20 + sec.minLimit * scale - 1.5f, 12, 3, 40), heavy ? new Color(1f, .35f, .3f) : new Color(.4f, 1f, .5f));
                Text(new Rect(26, 56, 400, 24), $"지금 경사 {Mathf.Atan(sim.GradeAt(sim.pos.y)) * Mathf.Rad2Deg:0}°   이번 고비 허용 무게 {sec.minLimit:0.0}" + (heavy ? "  너무 무겁다" : ""), 15, heavy ? new Color(1f, .5f, .45f) : new Color(.6f, 1f, .7f));
                Text(new Rect(26, 84, 500, 24), $"나뭇가지 {sim.Count(ItemKind.Branch)}   얼음 {sim.Count(ItemKind.Ice)}   당근 {sim.Count(ItemKind.Carrot)}   짐칸 {sim.held.Count}/{sim.Slots}", 15, white);
                string ahead = "";
                for (int i = sec.index; i < Mathf.Min(sec.index + 3, sim.sections.Count); i++)
                {
                    var n = sim.sections[i];
                    var gates = n.barriers.FindAll(b => !b.done && b.z1 > sim.pos.y).ConvertAll(b => $"{(b.gap ? "틈" : "불")}({Sim.Name(b.Needs)} {b.need})");
                    ahead += (i > sec.index ? "   다음 " : "앞길: ") + (gates.Count > 0 ? string.Join("+", gates) + " " : "") + $"비탈({n.minLimit:0.0})";
                }
                Text(new Rect(26, 112, 700, 22), ahead, 13, new Color(.85f, .9f, 1f));
            }

            float melt = sim.pos.y - sim.MeltRow;
            Text(new Rect(W - 420, 18, 400, 26), $"고도 {sim.Rock(sim.pos.x, sim.pos.y):0}m   정상까지 {Mathf.Max(0, sim.Flag.y - sim.pos.y):0}m", 17, white, TextAnchor.MiddleRight);
            Text(new Rect(W - 420, 48, 400, 24), melt > 0 ? $"녹는 선이 {melt:0}m 뒤에서 올라온다" : "눈이 다 녹았다! 위로!", 15, melt < 40 ? new Color(1f, .5f, .45f) : white, TextAnchor.MiddleRight);
            Fill(new Rect(W - 30, 90, 8, 480), new Color(.05f, .08f, .16f, .7f));
            float Y(float z) => 570 - 480 * Mathf.Clamp01(z / sim.D);
            Fill(new Rect(W - 30, Y(sim.MeltRow), 8, 570 - Y(sim.MeltRow)), new Color(.45f, .28f, .15f));
            GUI.DrawTexture(new Rect(W - 35, Y(sim.pos.y) - 9, 18, 18), dot);

            Text(new Rect(0, H - 40, W, 28), "WASD 구르기   왼클릭 눈 던지기(몸 소모)   오른클릭 당근 던지기   E 다리·불 끄기·동굴   Q 짐 버리기   R 다시", 14, white, TextAnchor.MiddleCenter);
            if (sim.Sliding) Text(new Rect(0, 600, W, 40), "뒤로 구른다! 눈을 던지거나 Q로 짐을 버려라", 24, new Color(1f, .5f, .45f), TextAnchor.MiddleCenter);
            else if (sim.mud[sim.Tile(sim.pos)]) Text(new Rect(0, 170, W, 40), "맨땅! 몸이 녹는다", 24, new Color(1f, .5f, .45f), TextAnchor.MiddleCenter);
            if (paused) Text(new Rect(0, 300, W, 60), "멈춤", 40, white, TextAnchor.MiddleCenter);
            if (!sim.over) return;
            Fill(new Rect(W / 2 - 270, 250, 540, 190), new Color(.05f, .08f, .16f, .9f));
            Text(new Rect(0, 270, W, 50), sim.won ? "정상에 도착했다!" : "녹아 버렸다", 36, white, TextAnchor.MiddleCenter, false);
            Text(new Rect(0, 330, W, 30), $"{sim.time:0}초   {sim.pos.y / sim.D * 100:0}% 지점   뒤로 구름 {sim.slides}번   틈에 빠짐 {sim.falls}번", 18, white, TextAnchor.MiddleCenter, false);
            Text(new Rect(0, 380, W, 30), "R 다시", 18, Color.yellow, TextAnchor.MiddleCenter, false);
        }
    }
}
