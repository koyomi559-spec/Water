using System.Collections;
using System.Collections.Generic;
using NUnit.Framework;
using UnityEngine;
using UnityEngine.Rendering;
using UnityEngine.Rendering.Universal;
using UnityEngine.TestTools;
using Water.Ocean;

[Category("LegacyDisabled")]
public sealed class OceanPlanarReflectionPlayModeTests
{
    private const string GlobalTexture = "_OceanPlanarReflectionTex";
    private const string GlobalParams = "_OceanPlanarReflectionParams";
    private readonly List<Object> createdObjects = new List<Object>();
    private readonly List<OceanPlanarReflection> suspendedReflections = new List<OceanPlanarReflection>();
    private Texture originalTexture;
    private Vector4 originalParams;

    [SetUp]
    public void SaveGlobals()
    {
        originalTexture = Shader.GetGlobalTexture(GlobalTexture);
        originalParams = Shader.GetGlobalVector(GlobalParams);
    }

    [UnityTearDown]
    public IEnumerator RestoreGlobalsAndDestroyObjects()
    {
        for (int i = createdObjects.Count - 1; i >= 0; i--)
            Object.Destroy(createdObjects[i]);

        createdObjects.Clear();
        yield return null;

        foreach (OceanPlanarReflection reflection in suspendedReflections)
        {
            if (reflection != null)
                reflection.enabled = true;
        }

        suspendedReflections.Clear();
        Shader.SetGlobalTexture(GlobalTexture, originalTexture);
        Shader.SetGlobalVector(GlobalParams, originalParams);
    }

    [UnityTest]
    public IEnumerator Reflection_RendersInUrpAndClearsForUnsupportedViewsAndOnDestroy()
    {
        Assert.That(GraphicsSettings.currentRenderPipeline, Is.InstanceOf<UniversalRenderPipelineAsset>());
        foreach (OceanPlanarReflection existing in Object.FindObjectsByType<OceanPlanarReflection>(FindObjectsSortMode.None))
        {
            if (!existing.isActiveAndEnabled)
                continue;

            suspendedReflections.Add(existing);
            existing.enabled = false;
        }

        var cameraTarget = Track(new RenderTexture(640, 360, 16));
        var camera = Track(new GameObject("B003 Test Main Camera")).AddComponent<Camera>();
        camera.tag = "MainCamera";
        camera.clearFlags = CameraClearFlags.SolidColor;
        camera.targetTexture = cameraTarget;
        camera.transform.SetPositionAndRotation(new Vector3(0f, 3f, -8f), Quaternion.Euler(12f, 0f, 0f));
        var light = Track(new GameObject("B003 Test Sun")).AddComponent<Light>();
        light.type = LightType.Directional;
        light.transform.rotation = Quaternion.Euler(45f, -30f, 0f);
        GameObject opaque = Track(GameObject.CreatePrimitive(PrimitiveType.Cube));
        opaque.transform.position = new Vector3(0f, 1f, 2f);
        GameObject ocean = Track(GameObject.CreatePrimitive(PrimitiveType.Plane));
        var oceanRenderer = ocean.GetComponent<MeshRenderer>();
        var reflection = ocean.AddComponent<OceanPlanarReflection>();

        int renderedFrames = 0;
        Vector4 renderedParams = default;
        Texture publishedTexture = null;
        RenderTexture activeTexture = null;
        bool reflectionPassActive = true;
        bool oceanRendererEnabled = false;
        // Sample the targeted camera's globals before another Game or Scene View camera can replace them.
        void Observe(ScriptableRenderContext context, Camera renderedCamera)
        {
            if (renderedCamera != camera)
                return;

            renderedFrames++;
            renderedParams = Shader.GetGlobalVector(GlobalParams);
            publishedTexture = Shader.GetGlobalTexture(GlobalTexture);
            activeTexture = reflection != null ? reflection.ActiveReflectionTexture : null;
            reflectionPassActive = OceanPlanarReflection.IsRenderingPlanarReflection;
            oceanRendererEnabled = oceanRenderer.enabled;
        }

        RenderPipelineManager.endCameraRendering += Observe;
        try
        {
            yield return null;
            yield return null;
            yield return null;

            Assert.That(renderedFrames, Is.GreaterThanOrEqualTo(2));
            Assert.That(reflectionPassActive, Is.False);
            Assert.That(oceanRendererEnabled, Is.True);
            Assert.That(activeTexture, Is.Not.Null);
            RenderTexture reflectionTarget = activeTexture;
            Assert.That(publishedTexture, Is.SameAs(reflectionTarget));
            Assert.That(reflectionTarget.IsCreated(), Is.True);
            Assert.That(reflectionTarget.antiAliasing, Is.EqualTo(1));
            Assert.That(reflectionTarget.width, Is.EqualTo(320));
            Assert.That(reflectionTarget.height, Is.EqualTo(180));
            Assert.That(renderedParams, Is.EqualTo(new Vector4(1f, 1f / 320f, 1f / 180f, 0f)));

            camera.orthographic = true;
            yield return null;
            Assert.That(renderedParams, Is.EqualTo(Vector4.zero));

            camera.orthographic = false;
            camera.transform.position = new Vector3(0f, -1f, -8f);
            renderedFrames = 0;
            yield return null;
            Assert.That(renderedFrames, Is.GreaterThan(0));
            Assert.That(renderedParams.x, Is.Zero);
            Assert.That(renderedParams.w, Is.Zero);
            Assert.That(publishedTexture, Is.Null);

            camera.transform.position = new Vector3(0f, 3f, -8f);
            yield return null;
            Assert.That(activeTexture, Is.SameAs(reflectionTarget));
            Assert.That(renderedParams.x, Is.EqualTo(1f));

            Object.Destroy(reflection);
            yield return null;
            Assert.That(reflectionTarget == null, Is.True, "The cached reflection target should be destroyed.");
            Assert.That(Shader.GetGlobalTexture(GlobalTexture), Is.Null);
            Assert.That(Shader.GetGlobalVector(GlobalParams), Is.EqualTo(Vector4.zero));
            Assert.That(OceanPlanarReflection.IsRenderingPlanarReflection, Is.False);
            LogAssert.NoUnexpectedReceived();
        }
        finally
        {
            RenderPipelineManager.endCameraRendering -= Observe;
        }
    }

    private T Track<T>(T created) where T : Object
    {
        createdObjects.Add(created);
        return created;
    }
}
