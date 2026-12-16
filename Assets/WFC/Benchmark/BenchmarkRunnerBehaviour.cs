using System.Collections;
using System.Collections.Generic;
using UnityEngine;

namespace WFC.Benchmark
{
    /// <summary>
    /// Runner of the benchmark scene (design 001 step 7). In a standalone player (the official numbers, ADR-002) it runs the
    /// suite on start, shows progress, writes the results and quits. V-Sync is switched off; each solver call runs inside
    /// one frame (frames only separate calls, never split a timed region). Escape cancels; partial results are kept.
    /// </summary>
    public sealed class BenchmarkRunnerBehaviour : MonoBehaviour
    {
        public BenchmarkSuite suite;
        public bool runOnStart = true;
        [Tooltip("Quit the player when the suite ends (ignored in the Editor).")]
        public bool quitWhenDone = true;

        private BenchmarkRun run;
        private string status = "";
        private readonly List<string> errors = new List<string>();

        private IEnumerator Start()
        {
            QualitySettings.vSyncCount = 0;
            Application.targetFrameRate = -1;
            if (!runOnStart) yield break;
            yield return null; // let the first frame (and the GPU device) settle
            yield return RunSuite();
        }

        public IEnumerator RunSuite()
        {
            if (suite == null) { status = "No suite assigned."; yield break; }
            errors.AddRange(BenchmarkRun.Check(suite));
            if (errors.Count > 0) { status = "Suite not valid."; yield break; }

            run = new BenchmarkRun(suite);
            Debug.Log($"[Benchmark] {run.ExperimentId}: {run.TotalRuns} runs -> {run.OutputDirectory}");
            var steps = run.Steps();
            while (steps.MoveNext())
            {
                status = steps.Current;
                yield return null;
            }
            status = run.Cancelled ? "Cancelled; partial results written." : "Done.";
            Debug.Log($"[Benchmark] {status} {run.OutputDirectory}");
            if (quitWhenDone && !Application.isEditor) Application.Quit();
        }

        private void Update()
        {
            if (run == null || run.Finished) return;
#if ENABLE_INPUT_SYSTEM
            var kb = UnityEngine.InputSystem.Keyboard.current;
            if (kb != null && kb.escapeKey.wasPressedThisFrame) run.Cancel();
#else
            if (Input.GetKeyDown(KeyCode.Escape)) run.Cancel();
#endif
        }

        private void OnGUI()
        {
            var r = new Rect(20, 20, Screen.width - 40, Screen.height - 40);
            string text = run == null
                ? status
                : $"{run.ExperimentId}\n{run.CompletedRuns} / {run.TotalRuns} runs\n{status}\n\nOutput: {run.OutputDirectory}\nEsc = cancel";
            if (errors.Count > 0) text += "\n\n" + string.Join("\n", errors);
            GUI.Label(r, text);
        }
    }
}
