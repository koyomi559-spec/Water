using UnityEditor;
using UnityEngine;
using Water.Ocean;

namespace Water.Editor
{
    [CustomEditor(typeof(OceanAtmosphereController))]
    public sealed class OceanAtmosphereControllerEditor : UnityEditor.Editor
    {
        private const string ApplyUndoName = "Apply Ocean Atmosphere Profile";
        private bool rebuildSpectra;

        public override void OnInspectorGUI()
        {
            serializedObject.Update();
            var currentProfile = (BuiltInOceanProfile)serializedObject.FindProperty("activeProfile").intValue;
            BuiltInOceanProfile? requestedProfile = null;

            using (new EditorGUI.DisabledScope(EditorApplication.isPlayingOrWillChangePlaymode
                && !Application.IsPlaying(target)))
            {
                rebuildSpectra = EditorGUILayout.ToggleLeft("Rebuild Spectra", rebuildSpectra);
                if (GUILayout.Button("GoldenCinematic"))
                    requestedProfile = BuiltInOceanProfile.GoldenCinematic;
                if (GUILayout.Button("CrystalShallows"))
                    requestedProfile = BuiltInOceanProfile.CrystalShallows;
                if (GUILayout.Button("NordicStorm"))
                    requestedProfile = BuiltInOceanProfile.NordicStorm;

                using (new EditorGUILayout.HorizontalScope())
                {
                    if (GUILayout.Button("Apply Now"))
                        requestedProfile = currentProfile;
                    if (GUILayout.Button("Reset Cloud Time (t=4s)"))
                        ((OceanAtmosphereController)target).SetCloudTime(4d);
                }
            }

            if (requestedProfile.HasValue)
                ApplyProfile(requestedProfile.Value);

            EditorGUILayout.Space();
            DrawDefaultInspector();
        }

        private void ApplyProfile(BuiltInOceanProfile profile)
        {
            var controller = (OceanAtmosphereController)target;
            if (Application.IsPlaying(controller))
            {
                controller.ApplyProfile(profile, rebuildSpectra);
                return;
            }

            Undo.SetCurrentGroupName(ApplyUndoName);
            Undo.RecordObject(controller, ApplyUndoName);
            var sun = (Light)serializedObject.FindProperty("sunLight").objectReferenceValue;
            if (sun != null)
            {
                Undo.RecordObject(sun, ApplyUndoName);
                Undo.RecordObject(sun.transform, ApplyUndoName);
            }

            Object renderSettings = Unsupported.GetRenderSettings();
            if (renderSettings != null)
                Undo.RecordObject(renderSettings, ApplyUndoName);

            var surface = (FFTOceanSurface)serializedObject.FindProperty("oceanSurface").objectReferenceValue;
            if (surface != null && controller.GetSpectrumPreset(profile) != null)
            {
                Undo.RecordObject(surface, ApplyUndoName);
                if (surface.TryGetComponent(out MeshRenderer renderer) && renderer.sharedMaterial != null)
                    Undo.RecordObject(renderer.sharedMaterial, ApplyUndoName);

                if (rebuildSpectra && surface.Bands != null)
                {
                    foreach (InitialSpectrumGenerator band in surface.Bands)
                    {
                        if (band != null)
                            Undo.RecordObject(band, ApplyUndoName);
                    }
                }
            }

            controller.ApplyProfile(profile, rebuildSpectra);
        }
    }
}
