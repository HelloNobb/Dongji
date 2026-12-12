// PROTOTYPE - 버릴 코드.
using System;
using UnityEditor;
using UnityEditor.Build.Reporting;
using UnityEngine;

namespace SnowClimb
{
    static class ClimbTools
    {
        [MenuItem("Prototype/Climb - Build Mac App")]
        static void Build()
        {
            var r = BuildPipeline.BuildPlayer(new[] { "Assets/PrototypeClimb/Climb.unity" }, "Builds/SnowClimb.app", BuildTarget.StandaloneOSX, BuildOptions.None);
            if (r.summary.result != BuildResult.Succeeded) throw new Exception("Build failed: " + r.summary.result);
        }

        // 무게를 조절하면 깰 수 있고, 무게를 무시하면 못 깨는지 확인한다.
        [MenuItem("Prototype/Climb - Balance Check")]
        static void Check()
        {
            const int games = 30;
            var won = new int[2];
            foreach (bool naive in new[] { true, false })
            {
                int wins = 0; float time = 0, floor = 0, slides = 0, falls = 0; string ends = "";
                for (int seed = 0; seed < games; seed++)
                {
                    var s = new Sim(new Tuning(), seed);
                    var bot = new Bot { naive = naive };
                    float top = 0;
                    while (!s.over && s.time < 1200)
                    {
                        s.Step(1 / 60f, bot.Play(s, 1 / 60f));
                        s.dirty.Clear();
                        top = Mathf.Max(top, s.pos.y);
                        if (float.IsNaN(s.pos.x) || s.held.Count > s.Slots + 1) throw new Exception("깨진 상태");
                    }
                    if (!s.over) throw new Exception($"끝나지 않는 판: naive={naive} seed={seed}");
                    if (s.won) wins++;
                    else ends += $" {(s.SectionAt(s.pos.y)?.index ?? 9) + 1}구간:{s.lastHurt}";
                    time += s.time; floor += (s.SectionAt(top)?.index ?? 9) + 1; slides += s.slides; falls += s.falls;
                }
                Debug.Log($"[BALANCE] {(naive ? "naive" : "careful")}: win {wins}/{games} time {time / games:0}s bestFloor {floor / games:0.0} slides {slides / games:0.0} falls {falls / games:0.0} lostAt{ends}");
                won[naive ? 0 : 1] = wins;
            }
            if (won[0] * 2 > won[1]) throw new Exception("무게를 무시해도 잘 이긴다");
        }
    }
}
