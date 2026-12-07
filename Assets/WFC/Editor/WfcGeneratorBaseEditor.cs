using UnityEditor;
using UnityEngine;

/// <summary>Inspector buttons for every WFC front-end (replaces the per-variant editors).</summary>
[CustomEditor(typeof(WfcGeneratorBase), true)]
public class WfcGeneratorBaseEditor : Editor
{
    public override void OnInspectorGUI()
    {
        DrawDefaultInspector();
        var wfc = (WfcGeneratorBase)target;

        GUILayout.Space(10);
        if (GUILayout.Button("Start Generation")) wfc.StartGeneration();
        if (GUILayout.Button("Stop and Clear Generation"))
        {
            wfc.StopGeneration();
            wfc.ClearHierarchy();
        }

        if (wfc.LastResult != null)
        {
            var s = wfc.LastResult.Stats;
            EditorGUILayout.HelpBox(
                $"Last run (seed {wfc.LastSeed}): {wfc.LastResult.Status}, {s.TotalMs:F1} ms, attempts {s.Attempts}\n" +
                $"Validation: {(wfc.LastValidation == null ? "n/a" : wfc.LastValidation.IsValid ? "valid" : "INVALID")}",
                wfc.LastValidation != null && wfc.LastValidation.IsValid ? MessageType.Info : MessageType.Warning);
        }
    }
}
