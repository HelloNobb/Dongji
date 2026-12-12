// PROTOTYPE - 버릴 코드. "물건을 품으려면 커야 하고, 비탈을 오르려면 가벼워야 한다"가 재미있는지 본다.
// 규칙만 담는다. 화면과 입력은 ClimbGame.cs가 맡는다.
// 좌표는 길 기준이다: x = 길 폭(0 낭떠러지, W 절벽), y = 길을 따라 온 거리. 나선으로 감는 일은 화면 쪽에서 한다.
using System;
using System.Collections.Generic;
using UnityEngine;

namespace SnowClimb
{
    public enum ItemKind { Branch, Ice, Carrot }
    public enum FoeKind { Rabbit, Fire }

    [Serializable]
    public class Tuning
    {
        [Header("몸 = HP = 탄약 = 짐칸 = 무게")]
        public float startBody = 8, maxBody = 30;
        public float gainPerMeter = .25f, speedSmall = 5.4f, speedBig = 3.8f;
        [Tooltip("물건 하나를 품는 데 필요한 몸. 몸이 줄면 넘친 물건이 빠진다.")]
        public float bodyPerItem = 2;
        [Tooltip("무게: 나뭇가지, 얼음, 당근")]
        public float[] itemWeights = { 1, 1.5f, .7f };
        [Header("비탈: 허용 무게 = 바닥값 + 계수 / 경사. 넘으면 뒤로 구른다")]
        public float limitBase = 2.5f, limitPerGrade = 4;
        public float slideBase = 3, slidePerWeight = .8f, slideMax = 10, fallDamage = 4;
        [Header("몸을 줄이는 곳 (이 아래로는 안 녹는다)")]
        public float campfireMelt = 2.2f, sunMelt = 1.3f, safeBody = 4;
        [Tooltip("틈을 건널 때 모자란 나뭇가지 하나를 몸으로 때우는 값")]
        public float bodyPerMissingBranch = 5;
        [Header("위험")]
        public float wallOfFireDps = 9, mudDps = 1.5f;
        public float meltDelay = 90, meltSecondsPerRow = .52f;
        public float foeEvery = 30;
        [Header("공격")]
        public float shotCost = .6f, shotDamage = 2;
        [Header("동굴")]
        public float caveMaxBody = 8;
        [Header("당근: 토끼가 먹느라 멈추는 시간과 냄새 맡는 거리")]
        public float carrotSeconds = 7, carrotSmell = 9;
    }

    public class Barrier { public bool gap, done; public float z0, z1, bridgeX; public int need; public ItemKind Needs => gap ? ItemKind.Branch : ItemKind.Ice; }
    public class Section
    {
        public int index;
        public float fieldZ, slopeZ, endZ, minLimit = 99;
        public List<(float z, float half, float grade)> climbs = new(); // 가파른 곳의 중심, 반폭, 가장 급한 경사
        public List<Barrier> barriers = new();
    }
    public class Item { public ItemKind kind; public Vector2 pos; public float lockFor; }
    public class Warm { public bool sun; public Vector2 pos; public float radius; }
    public class Cave { public Vector2 mouth, exit; public bool found; }
    public class Foe { public FoeKind kind; public Vector2 pos, home, roam, face = Vector2.down; public float hp, cd, hop, roamIn; public bool dead, eating; }
    public class Bait { public Vector2 pos; public float left; }
    public class Shot { public Vector2 pos, dir; public float left = 12; }

    public struct Controls { public Vector2 move, aim; public bool fire, use, drop, carrot; }
    public struct Fx { public Vector2 pos; public string text; public Color color; public bool hurt; }

    public class Sim
    {
        public const int W = 36, Field = 70;
        public readonly int D;
        public readonly Tuning t;
        readonly System.Random rng;
        public readonly float[] snow, grade; // grade는 행마다 (오른 높이 / 나아간 거리)
        public readonly bool[] mud;
        readonly float[] noise, rowHeight;
        readonly float seedX;

        public readonly List<Section> sections = new();
        public readonly List<Barrier> barriers = new();
        public readonly List<Item> items = new();
        public readonly List<Warm> warms = new();
        public readonly List<Cave> caves = new();
        public readonly List<Vector3> trees = new(); // x, z, 반지름
        public readonly List<Foe> foes = new();
        public readonly List<Shot> shots = new();
        public readonly List<Bait> baits = new();
        public readonly List<Fx> fx = new();
        public readonly List<int> dirty = new();
        public readonly List<ItemKind> held = new();

        public Vector2 pos = new(W / 2, 3), face = Vector2.up;
        public float body, slide, time, cd, climb, foeIn, hintIn;
        public int falls, slides;
        public string lastHurt = "햇볕";
        public bool over, won, warming;
        Vector2 climbTo, vel;
        bool sliding;

        public Vector2 Flag => new(W / 2, D - 8);
        public float Weight { get { float w = body; foreach (var k in held) w += t.itemWeights[(int)k]; return w; } }
        public float GradeAt(float z) => grade[Mathf.Clamp((int)z, 0, D - 1)];
        public float LimitOf(float g) => g < .1f ? 99 : t.limitBase + t.limitPerGrade / g;
        public int Slots => (int)(body / t.bodyPerItem);
        public float Radius => .3f + .042f * body;
        public bool Sliding => sliding;
        public float MeltRow => (time - t.meltDelay) / t.meltSecondsPerRow;
        public int Count(ItemKind k) => held.FindAll(x => x == k).Count;
        public Section SectionAt(float z) { foreach (var s in sections) if (z < s.endZ) return s; return null; }

        public Sim(Tuning tuning, int seed)
        {
            t = tuning; rng = new System.Random(seed);
            body = t.startBody; foeIn = t.foeEvery; seedX = R(0, 999);

            // 관문: 양수 = 틈(나뭇가지 수), 음수 = 불(얼음 수). 비탈: (길이, 경사) 묶음. 위로 갈수록 급해진다.
            var plan = new (int[] gates, (int length, float grade)[] slope)[]
            {
                (new[] { 3 },     new[] { (14, .25f), (10, .35f) }),
                (new[] { -2 },    new[] { (12, .3f), (8, .5f) }),
                (new int[0],      new[] { (12, .4f), (6, .15f), (10, .5f) }),
                (new[] { 3 },     new[] { (18, .45f) }),
                (new[] { -3 },    new[] { (10, .3f), (10, .6f) }),
                (new[] { 3 },     new[] { (8, .55f), (6, .15f), (8, .55f) }),
                (new[] { -2, 3 }, new[] { (18, .5f) }),
                (new int[0],      new[] { (12, .7f) }),
                (new[] { 3 },     new[] { (10, .4f), (10, .8f) }),
            };
            var rows = new List<float>();
            foreach (var (gates, slope) in plan)
            {
                var s = new Section { index = sections.Count, fieldZ = rows.Count };
                for (int r = 0; r < Field; r++) rows.Add(0);
                foreach (int n in gates)
                {
                    var b = new Barrier { gap = n > 0, need = Mathf.Abs(n), z0 = rows.Count, z1 = rows.Count + 3 };
                    s.barriers.Add(b); barriers.Add(b);
                    for (int r = 0; r < 10; r++) rows.Add(0);
                }
                if (gates.Length == 0) for (int r = 0; r < 7; r++) rows.Add(0);
                s.slopeZ = rows.Count;
                foreach (var (length, g) in slope)
                {
                    s.minLimit = Mathf.Min(s.minLimit, LimitOf(g));
                    s.climbs.Add((rows.Count + length / 2f, length * .5f + 10, g));
                    for (int r = 0; r < length; r++) rows.Add(0);
                }
                s.endZ = rows.Count;
                sections.Add(s);
            }
            for (int r = 0; r < 20; r++) rows.Add(0);
            grade = rows.ToArray(); D = grade.Length;
            // 평지와 비탈을 나누지 않는다. 늘 완만하게 오르다가 군데군데 서서히 가팔라진다.
            for (int r = 0; r < D; r++)
            {
                float calm = .045f + .035f * Mathf.Sin(r * .11f), steep = 0;
                foreach (var s in sections)
                    foreach (var (z, half, g) in s.climbs)
                        if (Mathf.Abs(r - z) < half) steep = Mathf.Max(steep, g * Mathf.Pow(Mathf.Cos((r - z) / half * Mathf.PI / 2), 1.5f));
                grade[r] = r > D - 16 ? .02f : Mathf.Max(calm, steep);
            }
            rowHeight = new float[D + 1];
            for (int r = 0; r < D; r++) rowHeight[r + 1] = rowHeight[r] + grade[r];

            snow = new float[W * D]; noise = new float[W * D]; mud = new bool[W * D];
            for (int i = 0; i < snow.Length; i++) { noise[i] = R(0, 1); snow[i] = R(.8f, 1); }
            foreach (var s in sections) Furnish(s);
            AddCave(1); AddCave(4); AddCave(6);
            trees.RemoveAll(q => caves.Exists(c => (c.exit - new Vector2(q.x, q.y)).magnitude < 2.5f || (c.mouth - new Vector2(q.x, q.y)).magnitude < 1.8f));
        }

        float R(float a, float b) => a + (float)rng.NextDouble() * (b - a);
        Vector2 Spot(Section s, float margin = 3) => new(R(margin, W - margin), s.fieldZ + R(4, Field - 3));

        void Furnish(Section s)
        {
            int i = s.index;
            // 들판에는 모닥불, 비탈 바로 앞에는 양지. 오르기 직전에 무게를 맞출 수 있어야 한다.
            warms.Add(new Warm { sun = true, pos = new Vector2(R(7, W - 7), s.slopeZ - 3.5f), radius = 3.2f });
            warms.Add(new Warm { pos = new Vector2(R(7, W - 7), s.fieldZ + R(30, Field - 8)), radius = 3.2f });

            for (int n = 0; n < 8 - i; n++) // 가파른 곳 길섶에도 나무가 이어진다
                trees.Add(new Vector3(n % 2 == 0 ? R(1, 5) : R(W - 5, W - 1), R(s.slopeZ, s.endZ), .7f));
            // 위로 갈수록 나무가 없다. 나뭇가지는 아래에서 챙겨 올라가야 한다.
            int[] treeCount = { 20, 22, 18, 5, 8, 3, 3, 6, 1 }, branches = { 6, 4, 6, 1, 5, 1, 3, 5, 1 },
                ice = { 0, 5, 2, 2, 6, 2, 5, 2, 2 }, carrots = { 1, 2, 4, 2, 2, 2, 2, 4, 2 }, packs = { 1, 1, 3, 1, 1, 1, 1, 3, 2 }, fires = { 0, 0, 0, 2, 2, 3, 3, 1, 4 };
            int Spread(int n) => n > 1 ? n * 3 / 2 : n; // 넓어진 만큼 늘리되, 귀한 층은 그대로 둔다
            for (int n = 0; n < treeCount[i] * 3; n++)
            {
                var p = Spot(s, 1.5f);
                if (Clear(p, 2.5f)) trees.Add(new Vector3(p.x, p.y, .7f));
            }
            for (int n = 0; n < Spread(branches[i]); n++) Put(ItemKind.Branch);
            for (int n = 0; n < Spread(ice[i]); n++) Put(ItemKind.Ice);
            void Put(ItemKind k)
            {
                Vector2 p; int tries = 0;
                do p = Spot(s); while (!Clear(p, 2) && tries++ < 50);
                items.Add(new Item { kind = k, pos = p });
            }
            for (int n = 0; n < Spread(carrots[i]); n++) Put(ItemKind.Carrot);
            // 토끼는 둘씩 몰려다닌다. 싸우면 몸이 축나니 당근을 던지고 지나가는 편이 싸다.
            for (int n = 0; n < packs[i]; n++)
            {
                AddFoe(FoeKind.Rabbit, s);
                var mate = foes[^1];
                foes.Add(new Foe { kind = FoeKind.Rabbit, pos = mate.pos + Vector2.right, home = mate.home, roam = mate.home, hp = mate.hp });
            }
            for (int n = 0; n < fires[i]; n++) AddFoe(FoeKind.Fire, s);
        }

        bool Clear(Vector2 p, float gap)
        {
            if ((p - pos).magnitude < gap + 2) return false;
            foreach (var w in warms) if ((w.pos - p).magnitude < w.radius + 1) return false;
            foreach (var q in trees) if ((new Vector2(q.x, q.y) - p).magnitude < gap) return false;
            foreach (var q in items) if ((q.pos - p).magnitude < gap) return false;
            return true;
        }

        // 오른쪽 절벽에 숨은 좁은 동굴. 관문과 비탈을 건너뛰어 다음 들판으로 나온다.
        void AddCave(int index)
        {
            var mouth = new Vector2(W - 1.2f, sections[index].fieldZ + R(12, 26));
            caves.Add(new Cave { mouth = mouth, exit = new Vector2(W - 1.6f, sections[index + 1].fieldZ + 3) });
            for (int k = -1; k <= 1; k++) trees.Add(new Vector3(W - 4.6f + Mathf.Abs(k) * .6f, mouth.y + k * 2.2f, .7f));
        }

        // ---------- 지형 ----------

        public int Tile(Vector2 p) => Mathf.Clamp((int)p.y, 0, D - 1) * W + Mathf.Clamp((int)p.x, 0, W - 1);
        public Barrier GapAt(float z) => barriers.Find(b => b.gap && z > b.z0 && z < b.z1);
        public float Rock(float x, float z)
        {
            int r = Mathf.Clamp((int)z, 0, D - 1);
            float h = Mathf.Lerp(rowHeight[r], rowHeight[r + 1], Mathf.Clamp01(z - r));
            float flat = 1; // 관문 앞뒤만 고르게 하고 나머지는 굴곡을 준다
            foreach (var b in barriers) flat = Mathf.Min(flat, Mathf.Clamp01((Mathf.Max(b.z0 - z, z - b.z1) - .5f) / 5));
            return h + (Mathf.PerlinNoise(x * .09f + seedX, z * .09f) * 1.5f + Mathf.PerlinNoise(x * .25f, z * .25f + seedX) * .35f) * flat;
        }
        public float Ground(Vector2 p) => Rock(p.x, p.y) + (GapAt(p.y) != null ? .15f : snow[Tile(p)] * .45f);

        void Wear(int i, float amount)
        {
            float old = snow[i];
            snow[i] = Mathf.Max(0, old - amount);
            if (Mathf.Ceil(old * 4) != Mathf.Ceil(snow[i] * 4)) dirty.Add(i);
        }

        void Melt()
        {
            int top = Mathf.Min(D - 1, (int)MeltRow);
            for (int i = Mathf.Max(0, top - 7) * W; i < (top + 1) * W; i++)
                if (!mud[i] && i / W + noise[i] * 6 < MeltRow) { mud[i] = true; snow[i] = 0; dirty.Add(i); }
        }

        // ---------- 한 프레임 ----------

        void Say(Vector2 p, string s, Color c) => fx.Add(new Fx { pos = p, text = s, color = c });
        void Hurt(float dmg, string by) { body -= dmg; lastHurt = by; fx.Add(new Fx { pos = pos, text = "-" + dmg, color = Color.red, hurt = true }); }
        void Hint(string s) { if (hintIn > 0) return; hintIn = 1.5f; Say(pos, s, Color.yellow); }

        public void Step(float dt, Controls c)
        {
            fx.Clear();
            if (over) return;
            time += dt; cd -= dt; hintIn -= dt;
            Melt();
            if (climb > 0) { if ((climb -= dt) <= 0) { climb = 0; pos = climbTo; } }
            else
            {
                Roll(Vector2.ClampMagnitude(c.move, 1), dt);
                Heat(dt);
                Items(dt);
                if (c.use) Use();
                if (c.drop && held.Count > 0) { Drop("버렸다", 4); if (held.Count > 1) { held.Insert(0, held[^1]); held.RemoveAt(held.Count - 1); } } // 다음 번에는 다른 물건이 나온다
                if (c.carrot) ThrowCarrot(c.aim);
                if (c.fire) Fire(c.aim);
            }
            StepShots(dt);
            StepFoes(dt);
            if (body <= 0) { body = 0; over = true; }
            else if ((pos - Flag).magnitude < 2) over = won = true;
        }

        void Roll(Vector2 move, float dt)
        {
            var v = move * Mathf.Lerp(t.speedSmall, t.speedBig, body / t.maxBody);
            float g = GradeAt(pos.y);
            bool slope = g > .1f;
            if (slope)
            {
                float limit = LimitOf(g), extra = Weight - limit;
                if (v.y > 0) v.y *= extra > 0 ? .2f : Mathf.Clamp(1.1f - .75f * Weight / limit, .3f, 1);
                slide = extra > 0 ? Mathf.Max(-t.slideMax, slide - (t.slideBase + extra * t.slidePerWeight) * dt) : Mathf.MoveTowards(slide, 0, 8 * dt);
            }
            else slide = Mathf.MoveTowards(slide, 0, 6 * dt);
            if (!sliding && slide < -1.5f) { sliding = true; slides++; Say(pos, "무거워서 미끄러진다!", Color.red); }
            if (slide > -.3f) sliding = false;
            vel = Vector2.MoveTowards(vel, v, Mathf.Lerp(32, 13, body / t.maxBody) * dt); // 클수록 굼뜨게 출발하고 멈춘다
            v = vel;
            v.y += slide;
            if (v.sqrMagnitude < .0001f) return;

            var next = pos + v * dt;
            next.x = Mathf.Clamp(next.x, 1, W - 1); next.y = Mathf.Clamp(next.y, 1, D - 1);
            foreach (var q in trees)
            {
                var away = next - new Vector2(q.x, q.y);
                float need = q.z + Mathf.Min(Radius, .8f);
                if (away.magnitude < need) next = new Vector2(q.x, q.y) + (away.sqrMagnitude < .001f ? Vector2.left : away.normalized) * need;
            }
            if (GapAt(next.y) is { } gap && !(gap.done && Mathf.Abs(next.x - gap.bridgeX) < 1.5f))
            {
                if (sliding)
                {
                    falls++; slide = 0; sliding = false;
                    Hurt(t.fallDamage, "추락"); Say(pos, "틈에 빠졌다가 기어 나왔다", Color.red);
                    pos = new Vector2(pos.x, gap.z0 - 1.5f);
                    return;
                }
                next.y = pos.y;
                if (GapAt(pos.y) != null) next.x = pos.x; // 다리 옆으로는 못 내려간다
            }
            float dist = (next - pos).magnitude;
            if (dist > .0001f && !sliding && move != Vector2.zero) face = move.normalized;
            pos = next;
            int i = Tile(pos);
            if (GapAt(pos.y) == null && snow[i] > .1f && body < t.maxBody)
            {
                body = Mathf.Min(t.maxBody, body + dist * t.gainPerMeter * (slope ? .5f : 1));
                Wear(i, dist * .45f);
            }
        }

        void Heat(float dt)
        {
            warming = false;
            foreach (var w in warms)
                if ((w.pos - pos).magnitude < w.radius && body > t.safeBody)
                {
                    warming = true;
                    body = Mathf.Max(t.safeBody, body - (w.sun ? t.sunMelt : t.campfireMelt) * dt);
                }
            foreach (var b in barriers)
                if (!b.gap && !b.done && pos.y > b.z0 && pos.y < b.z1) { body -= t.wallOfFireDps * dt; lastHurt = "불길"; Hint("뜨거워!"); }
            if (mud[Tile(pos)]) { body -= t.mudDps * dt; lastHurt = "녹은 땅"; }
        }

        void Items(float dt)
        {
            while (held.Count > Slots) Drop("몸이 작아져서 빠졌다");
            for (int i = items.Count - 1; i >= 0; i--)
            {
                var it = items[i];
                if ((it.lockFor -= dt) > 0 || (it.pos - pos).magnitude > Radius + .6f) continue;
                if (held.Count >= Slots) { Hint($"몸 {(held.Count + 1) * t.bodyPerItem:0}은 돼야 품는다"); continue; }
                held.Add(it.kind);
                items.RemoveAt(i);
                Say(pos, "+" + Name(it.kind), Color.white);
            }
        }
        public static string Name(ItemKind k) => k == ItemKind.Branch ? "나뭇가지" : k == ItemKind.Ice ? "얼음" : "당근";

        void Drop(string why, float lockFor = 1.5f)
        {
            var k = held[^1];
            held.RemoveAt(held.Count - 1);
            float a = R(0, 6.28f);
            var p = pos + new Vector2(Mathf.Cos(a), Mathf.Sin(a)) * (Radius + 1);
            p.x = Mathf.Clamp(p.x, 2, W - 2); p.y = Mathf.Clamp(p.y, 2, D - 2);
            if (GapAt(p.y) is { } g) p.y = g.z0 - 1;
            items.Add(new Item { kind = k, pos = p, lockFor = lockFor });
            Say(pos, Name(k) + ": " + why, Color.yellow);
        }

        public Barrier Near() => barriers.Find(b => !b.done && pos.y < b.z0 + .2f && pos.y > b.z0 - 3);
        public Cave NearCave(out bool atMouth)
        {
            foreach (var c in caves)
            {
                if (!c.found && (c.mouth - pos).magnitude < 5) { c.found = true; Say(c.mouth, "숨은 동굴 발견!", Color.cyan); }
                atMouth = (c.mouth - pos).magnitude < 2.2f;
                if (c.found && (atMouth || (c.exit - pos).magnitude < 2.2f)) return c;
            }
            atMouth = false;
            return null;
        }

        public float BodyCost(Barrier b) => b.gap ? Mathf.Max(0, b.need - Count(ItemKind.Branch)) * t.bodyPerMissingBranch : 0;

        void Use()
        {
            if (NearCave(out bool atMouth) is { } cave)
            {
                if (body > t.caveMaxBody) { Hint($"입구가 좁다. 몸 {t.caveMaxBody:0} 이하만"); return; }
                climbTo = atMouth ? cave.exit : cave.mouth; climb = 1.6f; slide = 0;
                return;
            }
            if (Near() is not { } b) return;
            int have = Count(b.Needs);
            if (have < b.need)
            {
                float cost = BodyCost(b);
                if (!b.gap || body < cost + 2) { Hint(b.gap ? $"나뭇가지 {have}/{b.need}, 몸으로 때우려면 {cost + 2:0} 필요" : $"얼음 {have}/{b.need}"); return; }
                Hurt(cost, "틈 메우기");
            }
            for (int i = 0; i < b.need; i++) held.Remove(b.Needs);
            b.done = true; b.bridgeX = pos.x;
            Say(pos, b.gap ? "다리 완성!" : "불을 껐다!", Color.white);
        }

        // ---------- 적과 공격 ----------

        void AddFoe(FoeKind k, Section s)
        {
            Vector2 p; int tries = 0;
            do p = Spot(s); while ((p - pos).magnitude < 11 && tries++ < 50);
            foes.Add(new Foe { kind = k, pos = p, home = p, roam = p, hp = 6 });
        }

        void Fire(Vector2 aim)
        {
            if (cd > 0) return;
            if (body - t.shotCost < 2) { Hint("몸이 작아 못 던진다"); return; }
            var d = aim - pos;
            if (d.sqrMagnitude < .01f) return;
            cd = .28f; body -= t.shotCost; face = d.normalized;
            shots.Add(new Shot { pos = pos, dir = face });
        }

        void ThrowCarrot(Vector2 aim)
        {
            if (!held.Remove(ItemKind.Carrot)) { Hint("당근이 없다"); return; }
            var p = pos + Vector2.ClampMagnitude(aim - pos, 9);
            baits.Add(new Bait { pos = new Vector2(Mathf.Clamp(p.x, 1, W - 1), Mathf.Clamp(p.y, 1, D - 1)), left = t.carrotSeconds });
            Say(pos, "당근 던지기!", new Color(1f, .6f, .2f));
        }

        void StepShots(float dt)
        {
            foreach (var s in shots)
            {
                s.pos += s.dir * 16 * dt; s.left -= 16 * dt;
                if (s.pos.x < 0 || s.pos.x > W) { s.left = 0; continue; }
                foreach (var f in foes)
                {
                    if (f.dead || (f.pos - s.pos).magnitude > 1) continue;
                    f.hp -= t.shotDamage; s.left = 0; f.dead = f.hp <= 0;
                    fx.Add(new Fx { pos = f.pos, color = f.kind == FoeKind.Fire ? new Color(1f, .5f, .1f) : Color.white });
                    break;
                }
            }
            shots.RemoveAll(s => s.left <= 0);
            foes.RemoveAll(f => f.dead);
        }

        void StepFoes(float dt)
        {
            if ((foeIn -= dt) <= 0)
            {
                foeIn = t.foeEvery;
                if (SectionAt(pos.y) is { } s) AddFoe(s.index >= 2 && rng.Next(2) == 0 ? FoeKind.Fire : FoeKind.Rabbit, s);
            }
            foreach (var b in baits) b.left -= dt;
            baits.RemoveAll(b => b.left <= 0);
            foreach (var f in foes)
            {
                f.cd -= dt;
                var to = pos - f.pos;
                var bait = f.kind == FoeKind.Rabbit ? baits.Find(b => (b.pos - f.pos).magnitude < t.carrotSmell) : null;
                f.eating = bait != null && (bait.pos - f.pos).magnitude < .9f;
                if (f.eating) continue;
                bool hunt = climb <= 0 && to.magnitude < 8;
                if (bait != null) { to = bait.pos - f.pos; hunt = true; }
                else if (!hunt)
                {
                    if ((f.roamIn -= dt) <= 0) { f.roamIn = R(2, 5); f.roam = f.home + new Vector2(R(-5, 5), R(-4, 4)); }
                    to = f.roam - f.pos;
                }
                else if (to.magnitude < Radius + .7f)
                {
                    if (f.cd > 0) continue;
                    f.cd = 1.1f;
                    Hurt(f.kind == FoeKind.Fire ? 3 : 2, f.kind == FoeKind.Fire ? "불덩이" : "토끼");
                    if (f.kind == FoeKind.Fire && held.Count > 0) Drop("불에 맞아 떨어졌다");
                    continue;
                }
                if (to.magnitude < .3f) continue;
                f.face = to.normalized; f.hop += dt;
                var n = f.pos + f.face * (hunt ? (f.kind == FoeKind.Fire ? 3.2f : 4.2f) : 1.5f) * dt;
                var home = SectionAt(f.home.y); // 적은 자기 들판을 벗어나지 않는다
                f.pos = new Vector2(Mathf.Clamp(n.x, 1, W - 1), Mathf.Clamp(n.y, home.fieldZ + 1, home.fieldZ + Field - 1));
            }
        }
    }

    // 깰 수 있는 판인지 확인하고 스크린샷을 찍는 자동 플레이어. 사람의 재미를 대신 판단하지는 않는다.
    public class Bot
    {
        public bool naive; // 물건은 줍지만 무게를 신경 쓰지 않는다
        public string plan = "";
        Vector2 last, roam; float stuck, dodge, dropIn, baitIn; int wander;
        readonly System.Random rng = new(1);

        public Controls Play(Sim s, float dt)
        {
            var c = new Controls();
            dropIn -= dt; baitIn -= dt;
            Foe foe = null; float d = 7; int rabbits = 0;
            foreach (var f in s.foes)
            {
                if (f.eating) continue;
                float q = (f.pos - s.pos).magnitude;
                if (q < 6 && f.kind == FoeKind.Rabbit) rabbits++;
                if (q < d) { d = q; foe = f; }
            }
            if (rabbits >= 2 && baitIn <= 0 && s.Count(ItemKind.Carrot) > 0) { c.carrot = true; c.aim = foe.pos; baitIn = 5; }
            else if (foe != null && s.body > 5 && baitIn < 3) { c.fire = true; c.aim = foe.pos; }

            var goal = Goal(s, ref c);
            c.move = (goal - s.pos).magnitude < .25f ? Vector2.zero : (goal - s.pos).normalized;
            // 나무에 걸리면 잠깐 옆으로 비킨다
            stuck = c.move != Vector2.zero && (s.pos - last).magnitude < .8f * dt ? stuck + dt : 0;
            last = s.pos;
            if (stuck > .3f) { dodge = .5f; stuck = 0; wander++; }
            if ((dodge -= dt) > 0) c.move = new Vector2(c.move.y, -c.move.x) * (wander % 2 == 0 ? 1 : -1) + c.move * .2f;
            return c;
        }

        Vector2 Goal(Sim s, ref Controls c)
        {
            var sec = s.SectionAt(s.pos.y);
            if (sec == null) { plan = "정상"; return s.Flag; }
            var up = new Vector2(Mathf.Clamp(s.pos.x, 4, Sim.W - 4), s.pos.y + 5);

            int Here(Section q, ItemKind k) => s.items.FindAll(i => i.kind == k && s.SectionAt(i.pos.y) == q).Count;
            int Need(Section q, ItemKind k) { int n = 0; foreach (var b in q.barriers) if (!b.done && b.Needs == k) n += b.need; return n; }
            // 위층에 모자란 나뭇가지는 여기서 챙겨 올라간다
            int later = 0;
            if (sec.index + 1 < s.sections.Count) { var n = s.sections[sec.index + 1]; later = Mathf.Max(0, Need(n, ItemKind.Branch) - Here(n, ItemKind.Branch)); }
            int branch = Need(sec, ItemKind.Branch) + later, ice = Need(sec, ItemKind.Ice);
            int Want(ItemKind k) => k == ItemKind.Branch ? branch : k == ItemKind.Ice ? ice : 1;
            bool Surplus() => s.held.Count > 0 && s.Count(s.held[^1]) > Want(s.held[^1]);

            if (s.pos.y > sec.slopeZ - 6.8f)
            {
                plan = "비탈";
                if (naive) return up;
                if (s.pos.y > sec.slopeZ - 1)
                {
                    // 비탈에서 무거워지면 눈을 던지거나 물건을 버려 가볍게 한다
                    if (s.Weight > s.LimitOf(Mathf.Max(s.GradeAt(s.pos.y), s.GradeAt(s.pos.y + 3))) - .8f)
                    {
                        if (s.body > s.held.Count * s.t.bodyPerItem + 1 && s.body > 3) { c.fire = true; c.aim = s.pos + Vector2.up * 5; }
                        else if (s.held.Count > 0 && dropIn <= 0) { c.drop = true; dropIn = .6f; }
                    }
                    return up;
                }
                float goalWeight = sec.minLimit - (s.warming ? 3 : 2.2f);
                if (s.Weight <= goalWeight) return up;
                plan = "양지";
                if (dropIn <= 0 && s.held.Count > 0 && (Surplus() || s.body < s.held.Count * s.t.bodyPerItem + .3f)) { c.drop = true; dropIn = .6f; }
                return s.warms.Find(w => w.sun && s.SectionAt(w.pos.y) == sec).pos;
            }

            bool first = sec.barriers.Count == 0 || !sec.barriers[0].done;
            if (first && (s.Count(ItemKind.Branch) < branch || s.Count(ItemKind.Ice) < ice))
            {
                Item best = null; float bd = 999;
                foreach (var it in s.items)
                {
                    if (it.kind == ItemKind.Carrot || s.SectionAt(it.pos.y) != sec || it.pos.y > sec.fieldZ + Sim.Field || s.Count(it.kind) >= Want(it.kind)) continue;
                    float q = (it.pos - s.pos).magnitude;
                    if (q < bd) { bd = q; best = it; }
                }
                bool tooSmall = best == null && sec.barriers.Count > 0 && s.BodyCost(sec.barriers[0]) is var cost && cost > 0 && s.body < cost + 6;
                if (best != null || tooSmall)
                {
                    if (best != null && s.held.Count < s.Slots) { plan = "줍기"; return best.pos; }
                    plan = "키우기";
                    if (dropIn <= 0 && Surplus()) { plan = "버리기"; c.drop = true; dropIn = 1; }
                    for (int i = 0; i < 20 && (roam.y < sec.fieldZ || (roam - s.pos).magnitude < 1.5f || s.warms.Exists(w => (w.pos - roam).magnitude < w.radius + 2)); i++)
                        roam = new Vector2(3 + (float)rng.NextDouble() * (Sim.W - 6), sec.fieldZ + 2 + (float)rng.NextDouble() * (Sim.Field - 5));
                    return roam;
                }
            }
            foreach (var b in sec.barriers)
            {
                if (s.pos.y > b.z1) continue;
                plan = b.gap ? "틈" : "불";
                if (!b.done && s.pos.y > b.z0 - 1.6f && (s.Count(b.Needs) >= b.need || b.gap && s.body > s.BodyCost(b) + 4)) c.use = true;
                if (!b.done && b.gap) return new Vector2(Mathf.Clamp(s.pos.x, 6, Sim.W - 6), b.z0 - 1);
                if (b.gap && Mathf.Abs(s.pos.x - b.bridgeX) > .8f) return new Vector2(b.bridgeX, b.z0 - .8f);
                return new Vector2(b.gap ? b.bridgeX : s.pos.x, b.z1 + 1.5f);
            }
            plan = "전진";
            return up;
        }
    }
}
