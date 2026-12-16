using System.Collections;
using System.Reflection;
using NUnit.Framework;
using UnityEngine;
using UnityEngine.TestTools;
using Water.Ocean;
using Object = UnityEngine.Object;

namespace Water.Tests.PlayMode
{
    /// <summary>
    /// Migrated out of EditMode (C-57) so it runs in a clean PlayMode camera context
    /// without hijacking the active Editor scene's Camera.main.
    /// </summary>
    public sealed class OceanWakeCruiseDiagnosticPlayModeTests
    {
        private static readonly FieldInfo OceanSurfaceField = typeof(OceanWakeCruiseController)
            .GetField("oceanSurface", BindingFlags.Instance | BindingFlags.NonPublic);

        [UnityTest]
        public IEnumerator CruiseDiagnosticCameraRestoresOriginalPoseAndBandWeights()
        {
            // Temporarily disable any pre-existing MainCamera so our isolated test camera is Camera.main.
            Camera existingMain = Camera.main;
            string existingTag = existingMain != null ? existingMain.tag : null;
            if (existingMain != null)
                existingMain.tag = "Untagged";

            var cameraObject = new GameObject("Isolated Diagnostic Main Camera") { tag = "MainCamera" };
            var camera = cameraObject.AddComponent<Camera>();
            camera.transform.SetPositionAndRotation(new Vector3(0f, 10f, -20f), Quaternion.Euler(15f, 0f, 0f));

            var ocean = new GameObject("Diagnostic Water");
            ocean.SetActive(false);
            var surface = ocean.AddComponent<FFTOceanSurface>();
            var probe = new GameObject("Diagnostic Probe");
            var controller = probe.AddComponent<OceanWakeCruiseController>();
            try
            {
                Assert.That(OceanSurfaceField, Is.Not.Null);
                OceanSurfaceField.SetValue(controller, surface);
                yield return null;

                Vector3 originalPosition = camera.transform.position;
                Quaternion originalRotation = camera.transform.rotation;
                Vector4 weights = new Vector4(0.35f, 0.8f, 0.65f, 0.2f);
                surface.BandWeights = weights;

                controller.SetDiagnosticCameraMode(WakeDiagnosticCameraMode.SternChase);
                Vector3 stern = camera.transform.position;
                Assert.That(stern, Is.Not.EqualTo(originalPosition));

                controller.SetDiagnosticCameraMode(WakeDiagnosticCameraMode.TopDown);
                Assert.That(Vector3.Dot(camera.transform.forward, Vector3.down), Is.GreaterThan(0.99f));
                Assert.That(camera.transform.position.y - probe.transform.position.y, Is.EqualTo(24f).Within(0.01f));

                controller.SetDiagnosticCalmWater(true);
                controller.SetDiagnosticCalmWater(true);
                Assert.That(surface.BandWeights, Is.EqualTo(Vector4.one * 0.05f));

                controller.SetDiagnosticCameraMode(WakeDiagnosticCameraMode.Default);
                Assert.That(camera.transform.position, Is.EqualTo(originalPosition));
                Assert.That(Quaternion.Angle(camera.transform.rotation, originalRotation), Is.LessThan(0.05f));
                Assert.That(surface.BandWeights, Is.EqualTo(weights));

                controller.SetDiagnosticCameraMode(WakeDiagnosticCameraMode.BowCloseUp);
                Assert.That(Vector3.Distance(camera.transform.position, probe.transform.position), Is.LessThan(6f));

                controller.SetDiagnosticCalmWater(true);
                controller.SetDiagnosticCalmWater(false);
                Assert.That(surface.BandWeights, Is.EqualTo(weights));

                controller.SetDiagnosticCalmWater(true);
                controller.enabled = false;
                Assert.That(camera.transform.position, Is.EqualTo(originalPosition));
                Assert.That(Quaternion.Angle(camera.transform.rotation, originalRotation), Is.LessThan(0.05f));
                Assert.That(surface.BandWeights, Is.EqualTo(weights));
            }
            finally
            {
                controller.enabled = false;
                Object.Destroy(probe);
                Object.Destroy(ocean);
                Object.Destroy(cameraObject);
                if (existingMain != null && !string.IsNullOrEmpty(existingTag))
                    existingMain.tag = existingTag;
            }
        }
    }
}
