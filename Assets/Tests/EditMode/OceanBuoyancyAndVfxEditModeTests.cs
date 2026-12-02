using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using NUnit.Framework;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;
using UnityEngine.SceneManagement;
using Water.Editor;
using Water.Ocean;
using Object = UnityEngine.Object;

public class OceanBuoyancyAndVfxEditModeTests
{
    private static readonly int ShoreZoneId = Shader.PropertyToID("_OceanShoreDampZone");
    private static readonly int ShoreParamsId = Shader.PropertyToID("_OceanShoreDampParams");
    private static readonly int EmissionColorId = Shader.PropertyToID("_EmissionColor");
    private readonly List<Object> transientAssets = new List<Object>();
    private Scene previewScene;
    private Vector4 oldShoreZone;
    private Vector4 oldShoreParams;

    [SetUp]
    public void SetUp()
    {
        oldShoreZone = Shader.GetGlobalVector(ShoreZoneId);
        oldShoreParams = Shader.GetGlobalVector(ShoreParamsId);
        Shader.SetGlobalVector(ShoreParamsId, Vector4.zero);
        previewScene = EditorSceneManager.NewPreviewScene();
    }

    [TearDown]
    public void TearDown()
    {
        if (previewScene.IsValid())
            EditorSceneManager.ClosePreviewScene(previewScene);
        foreach (Object asset in transientAssets)
            Object.DestroyImmediate(asset);
        transientAssets.Clear();
        Shader.SetGlobalVector(ShoreZoneId, oldShoreZone);
        Shader.SetGlobalVector(ShoreParamsId, oldShoreParams);
    }

    [Test]
    public void WaveSamplesAreRepeatableAndRespondToTimeAndShoreDamping()
    {
        Vector2 point = new Vector2(11f, 11f);
        OceanBuoyancy.SampleWaveSurface(null, point, 0.5, out float first, out Vector3 firstNormal);
        OceanBuoyancy.SampleWaveSurface(null, point, 4.0, out float later, out Vector3 laterNormal);
        OceanBuoyancy.SampleWaveSurface(null, point, 0.5, out float repeat, out Vector3 repeatNormal);

        Assert.That(float.IsFinite(first) && float.IsFinite(later), Is.True);
        AssertVectorFinite(firstNormal);
        AssertVectorFinite(laterNormal);
        Assert.That(firstNormal.magnitude, Is.EqualTo(1f).Within(1e-5f));
        Assert.That(repeat, Is.EqualTo(first));
        Assert.That(repeatNormal, Is.EqualTo(firstNormal));
        Assert.That(Mathf.Abs(first - later), Is.GreaterThan(1e-4f));
        Assert.That((firstNormal - laterNormal).sqrMagnitude, Is.GreaterThan(1e-6f));

        const float minScale = 0.2f;
        Shader.SetGlobalVector(ShoreZoneId, new Vector4(point.x, point.y, 5f, 12f));
        Shader.SetGlobalVector(ShoreParamsId, new Vector4(minScale, 1f, 1f, 0f));
        OceanBuoyancy.SampleWaveSurface(null, point, 0.5, out float damped, out Vector3 dampedNormal);
        Assert.That(damped, Is.EqualTo(first * minScale).Within(1e-6f));
        Assert.That(dampedNormal.x / dampedNormal.y, Is.EqualTo(firstNormal.x / firstNormal.y * minScale).Within(1e-6f));
        Assert.That(dampedNormal.z / dampedNormal.y, Is.EqualTo(firstNormal.z / firstNormal.y * minScale).Within(1e-6f));

        OceanBuoyancy.SampleWaveSurface(null, point, double.MaxValue, out float extreme, out Vector3 extremeNormal);
        Assert.That(float.IsFinite(extreme), Is.True);
        AssertVectorFinite(extremeNormal);
    }

    [Test]
    public void WaveSamplesUseBothLiveBandsAndTheirWeights()
    {
        GameObject node = CreateNode("Spectrum samples");
        var surface = node.AddComponent<FFTOceanSurface>();
        var band0 = node.AddComponent<InitialSpectrumGenerator>();
        var band1 = node.AddComponent<InitialSpectrumGenerator>();
        ConfigureBand(band0, 41, -85f);
        ConfigureBand(band1, 42, 32f);
        using (var serialized = new SerializedObject(surface))
        {
            SerializedProperty bands = serialized.FindProperty("bands");
            bands.GetArrayElementAtIndex(0).objectReferenceValue = band0;
            bands.GetArrayElementAtIndex(1).objectReferenceValue = band1;
            serialized.ApplyModifiedPropertiesWithoutUndo();
        }

        Vector2 point = new Vector2(11f, 11f);
        surface.BandWeights = new Vector4(1f, 0f, 0f, 0f);
        OceanBuoyancy.SampleWaveSurface(surface, point, 4.0, out float first, out _);
        surface.BandWeights = new Vector4(0f, 1f, 0f, 0f);
        OceanBuoyancy.SampleWaveSurface(surface, point, 4.0, out float second, out _);
        Assert.That(Mathf.Abs(first), Is.GreaterThan(1e-4f));
        Assert.That(Mathf.Abs(second), Is.GreaterThan(1e-4f));

        surface.BandWeights = Vector4.one;
        OceanBuoyancy.SampleWaveSurface(surface, point, 4.0, out float combined, out _);
        Assert.That(combined, Is.EqualTo(first + second).Within(1e-5f));
        band1.enabled = false;
        OceanBuoyancy.SampleWaveSurface(surface, point, 4.0, out float disabled, out _);
        Assert.That(disabled, Is.EqualTo(first).Within(1e-6f));
        surface.BandWeights = Vector4.zero;
        OceanBuoyancy.SampleWaveSurface(surface, point, 4.0, out float flat, out Vector3 normal);
        Assert.That(flat, Is.Zero);
        Assert.That(normal, Is.EqualTo(Vector3.up));
    }

    [Test]
    public void ExplicitSeekClampsTiltAndPreservesTheRestPose()
    {
        var buoyancy = CreateNode("Buoy").AddComponent<OceanBuoyancy>();
        using (var serialized = new SerializedObject(buoyancy))
        {
            serialized.FindProperty("tiltStrength").floatValue = 2f;
            serialized.FindProperty("maxTiltDegrees").floatValue = 0.5f;
            serialized.ApplyModifiedPropertiesWithoutUndo();
        }
        Vector3 rest = new Vector3(11f, 0.15f, 11f);
        buoyancy.SetRestPose(rest, 33f);
        buoyancy.EvaluateAtTime(4.0);
        Vector3 position = buoyancy.transform.position;
        Quaternion rotation = buoyancy.transform.rotation;
        buoyancy.EvaluateAtTime(0.5);
        buoyancy.EvaluateAtTime(4.0);

        Assert.That(buoyancy.transform.position, Is.EqualTo(position));
        Assert.That(Quaternion.Angle(rotation, buoyancy.transform.rotation), Is.LessThan(0.05f));
        Assert.That(position.x, Is.EqualTo(rest.x));
        Assert.That(position.z, Is.EqualTo(rest.z));
        AssertVectorFinite(position);
        float tilt = Vector3.Angle(Vector3.up, buoyancy.transform.up);
        Assert.That(tilt, Is.InRange(0.45f, 0.55f));
    }

    [Test]
    public void BeaconProfilesDriveThePropertyBlockAndLightWithoutChangingTheSharedMaterial()
    {
        GameObject node = CreateNode("Beacon");
        var beacon = node.AddComponent<OceanBuoyBeaconController>();
        var renderer = node.AddComponent<MeshRenderer>();
        var light = node.AddComponent<Light>();
        Shader shader = Shader.Find(OceanCoastalStageSetup.ShaderName);
        Assert.That(shader, Is.Not.Null);
        var material = Track(new Material(shader));
        var baseEmission = new Color(0.1f, 0.2f, 0.3f, 1f);
        material.SetColor(EmissionColorId, baseEmission);
        renderer.sharedMaterial = material;
        Bind(beacon, ("beaconRenderer", renderer), ("beaconLight", light));

        var block = new MaterialPropertyBlock();
        int sentinel = Shader.PropertyToID("_B005TestProperty");
        block.SetFloat(sentinel, 17f);
        renderer.SetPropertyBlock(block);
        float previousEmission = 0f;
        float previousLight = 0f;
        float previousProfileEmission = 0f;
        foreach (BuiltInOceanProfile profile in ProfilesByIntensity())
        {
            beacon.ApplyProfile(profile);
            beacon.EvaluatePulseAtTime(4.0);
            float profileEmission = beacon.GetEmissionIntensityForProfile(profile);
            renderer.GetPropertyBlock(block);
            Color value = block.GetColor(EmissionColorId);
            Assert.That(profileEmission, Is.GreaterThan(previousProfileEmission));
            Assert.That(value.r, Is.GreaterThan(previousEmission));
            Assert.That(light.intensity, Is.GreaterThan(previousLight));
            Assert.That(light.color.r, Is.GreaterThan(light.color.b));
            Assert.That(block.GetFloat(sentinel), Is.EqualTo(17f));
            previousEmission = value.r;
            previousLight = light.intensity;
            previousProfileEmission = profileEmission;
        }
        Assert.That(renderer.sharedMaterial, Is.SameAs(material));
        Assert.That(material.GetColor(EmissionColorId), Is.EqualTo(baseEmission));
    }

    [Test]
    public void ParticleProfilesSetRatesWindAndAlphaAndCanReplayTheSameFrame()
    {
        var vfx = CreateNode("Atmosphere VFX").AddComponent<OceanAtmosphereVfxController>();
        ParticleSystem reef = CreateEmitter("Reef");
        ParticleSystem crest = CreateEmitter("Crest");
        ParticleSystem mist = CreateEmitter("Mist");
        Bind(vfx, ("reefBreakSpray", reef), ("crestSpindrift", crest), ("lowSeaMist", mist));

        var previous = (reefRate: 0f, crestRate: 0f, mistRate: 0f, sprayAlpha: 0f, mistAlpha: 0f);
        foreach (BuiltInOceanProfile profile in ProfilesByIntensity())
        {
            vfx.ApplyProfile(profile);
            var settings = OceanAtmosphereVfxController.GetSettingsForProfile(profile);
            Assert.That(settings.reefRate, Is.GreaterThan(previous.reefRate));
            Assert.That(settings.crestRate, Is.GreaterThan(previous.crestRate));
            Assert.That(settings.mistRate, Is.GreaterThan(previous.mistRate));
            Assert.That(settings.sprayAlpha, Is.GreaterThan(previous.sprayAlpha));
            Assert.That(settings.mistAlpha, Is.GreaterThan(previous.mistAlpha));
            AssertEmitter(reef, settings.reefRate, settings.sprayAlpha, settings.windVelocity);
            AssertEmitter(crest, settings.crestRate, settings.sprayAlpha, settings.windVelocity);
            AssertEmitter(mist, settings.mistRate, settings.mistAlpha, settings.windVelocity);
            previous = (settings.reefRate, settings.crestRate, settings.mistRate, settings.sprayAlpha, settings.mistAlpha);
        }

        vfx.SimulateDeterministic(4.0);
        ParticleSystem.Particle[] reefFrame = GetParticles(reef);
        ParticleSystem.Particle[] crestFrame = GetParticles(crest);
        ParticleSystem.Particle[] mistFrame = GetParticles(mist);
        vfx.SimulateDeterministic(1.0);
        vfx.SimulateDeterministic(4.0);
        AssertParticleFrame(reef, 501u, reefFrame);
        AssertParticleFrame(crest, 502u, crestFrame);
        AssertParticleFrame(mist, 503u, mistFrame);
    }

    [Test]
    public void SprayShaderIsSupportedAndCompilesWithOneForwardPass()
    {
        Shader shader = Shader.Find(OceanB005StageSetup.SprayShaderName);
        Assert.That(shader, Is.Not.Null);
        Assert.That(shader.isSupported, Is.True);
        var material = Track(new Material(shader));
        Assert.That(material.passCount, Is.EqualTo(1));
        Assert.That(material.FindPass("UniversalForward"), Is.EqualTo(0));
        Assert.That(ShaderUtil.ShaderHasError(shader), Is.False,
            string.Join(Environment.NewLine, ShaderUtil.GetShaderMessages(shader).Select(message => message.message)));
    }

    [TestCase("OceanSprayAndMist.shader", 1)]
    [TestCase("FFTOcean.shader", 2048)]
    public void ShaderHasNoUtf8BomAndStaysWithinItsAuthoredVariantBudget(string file, int budget)
    {
        string path = Path.Combine(Application.dataPath, "Shader", file);
        byte[] bytes = File.ReadAllBytes(path);
        Assert.That(bytes.Take(3).SequenceEqual(new byte[] { 0xef, 0xbb, 0xbf }), Is.False);
        string source = Regex.Replace(File.ReadAllText(path), @"/\*[\s\S]*?\*/|//[^\r\n]*", string.Empty);
        MatchCollection programs = Regex.Matches(source, @"\bHLSLPROGRAM\b[\s\S]*?\bENDHLSL\b");
        Assert.That(programs.Count, Is.GreaterThan(0));

        foreach (Match program in programs)
        {
            int variants = 1;
            foreach (Match pragma in Regex.Matches(program.Value,
                @"^[ \t]*#pragma[ \t]+((?:shader_feature|multi_compile)\w*)[ \t]+([^\r\n]+)", RegexOptions.Multiline))
            {
                int keywords = Regex.Split(pragma.Groups[2].Value.Trim(), @"\s+").Length;
                bool optional = pragma.Groups[1].Value.StartsWith("shader_feature", StringComparison.Ordinal);
                variants = checked(variants * (optional && keywords == 1 ? 2 : keywords));
            }
            Assert.That(variants, Is.LessThanOrEqualTo(budget), file);
        }
    }

    [TestCase("Buoy_Hull", -1.75f, 1.05f, 1.55f)]
    [TestCase("Buoy_Tower", 1.02f, 2.85f, 0.89f)]
    [TestCase("Buoy_BeaconLens", 2.85f, 3.45f, 0.36f)]
    public void GeneratedBuoyMeshesHaveValidGeometryAndBounds(string name, float bottom, float top, float radius)
    {
        Mesh mesh = Track(name switch
        {
            "Buoy_Hull" => OceanB005StageSetup.BuildBuoyHull(),
            "Buoy_Tower" => OceanB005StageSetup.BuildBuoyTower(),
            _ => OceanB005StageSetup.BuildBuoyBeaconLens()
        });
        Assert.That(mesh.name, Is.EqualTo(name));
        Assert.That(mesh.vertexCount, Is.GreaterThan(64));
        Assert.That(mesh.bounds.min.y, Is.EqualTo(bottom).Within(1e-5f));
        Assert.That(mesh.bounds.max.y, Is.EqualTo(top).Within(1e-5f));
        Assert.That(mesh.bounds.extents.x, Is.EqualTo(radius).Within(1e-5f));
        Assert.That(mesh.bounds.extents.z, Is.EqualTo(radius).Within(1e-5f));
        Vector3[] vertices = mesh.vertices;
        Vector3[] normals = mesh.normals;
        Vector4[] tangents = mesh.tangents;
        Vector2[] uv = mesh.uv;
        Assert.That(normals.Length, Is.EqualTo(vertices.Length));
        Assert.That(tangents.Length, Is.EqualTo(vertices.Length));
        Assert.That(uv.Length, Is.EqualTo(vertices.Length));
        for (int i = 0; i < vertices.Length; i++)
        {
            AssertVectorFinite(vertices[i]);
            Vector3 tangent = tangents[i];
            Assert.That(normals[i].sqrMagnitude, Is.EqualTo(1f).Within(1e-4f));
            Assert.That(tangent.sqrMagnitude, Is.EqualTo(1f).Within(1e-4f));
            Assert.That(Vector3.Dot(tangent, normals[i]), Is.EqualTo(0f).Within(1e-4f));
            Assert.That(Mathf.Abs(tangents[i].w), Is.EqualTo(1f));
            Assert.That(float.IsFinite(uv[i].x) && float.IsFinite(uv[i].y), Is.True);
        }

        int[] triangles = mesh.triangles;
        Assert.That(triangles.Length, Is.GreaterThan(0));
        for (int i = 0; i < triangles.Length; i += 3)
        {
            int a = triangles[i];
            int b = triangles[i + 1];
            int c = triangles[i + 2];
            Vector3 face = Vector3.Cross(vertices[b] - vertices[a], vertices[c] - vertices[a]);
            Assert.That(Vector3.Dot(face, normals[a] + normals[b] + normals[c]), Is.GreaterThan(0f));
        }
    }

    private GameObject CreateNode(string name)
    {
        var node = EditorUtility.CreateGameObjectWithHideFlags(name, HideFlags.HideAndDontSave);
        SceneManager.MoveGameObjectToScene(node, previewScene);
        return node;
    }

    private ParticleSystem CreateEmitter(string name)
    {
        var system = CreateNode(name).AddComponent<ParticleSystem>();
        system.Stop(false, ParticleSystemStopBehavior.StopEmittingAndClear);
        var main = system.main;
        main.playOnAwake = false;
        main.startLifetime = 5f;
        return system;
    }

    private static void ConfigureBand(InitialSpectrumGenerator band, int seed, float direction)
    {
        band.seed = seed;
        band.useWindSpectrum = true;
        band.primaryWind = new InitialSpectrumGenerator.WindSpectrum
        {
            scale = 1f, windSpeed = 14f, fetch = 140000f, directionDegrees = direction, swell = 0.6f
        };
        band.secondaryWind = new InitialSpectrumGenerator.WindSpectrum
        {
            scale = 0.22f, windSpeed = 11f, fetch = 90000f, directionDegrees = direction + 65f, swell = 0.4f
        };
    }

    private static void AssertEmitter(ParticleSystem system, float rate, float alpha, Vector3 wind)
    {
        Assert.That(system.emission.rateOverTime.constant, Is.EqualTo(rate).Within(1e-5f));
        Assert.That(system.main.startColor.color.a, Is.EqualTo(alpha).Within(1e-4f));
        var velocity = system.velocityOverLifetime;
        Assert.That(velocity.space, Is.EqualTo(ParticleSystemSimulationSpace.World));
        Assert.That(new Vector3(velocity.x.constant, velocity.y.constant, velocity.z.constant), Is.EqualTo(wind));
    }

    private static ParticleSystem.Particle[] GetParticles(ParticleSystem system)
    {
        var particles = new ParticleSystem.Particle[system.particleCount];
        Assert.That(system.GetParticles(particles), Is.EqualTo(particles.Length));
        return particles;
    }

    private static void AssertParticleFrame(ParticleSystem system, uint seed, ParticleSystem.Particle[] expected)
    {
        Assert.That(system.useAutoRandomSeed, Is.False);
        Assert.That(system.randomSeed, Is.EqualTo(seed));
        Assert.That(expected, Is.Not.Empty);
        ParticleSystem.Particle[] actual = GetParticles(system);
        Assert.That(actual.Length, Is.EqualTo(expected.Length));
        for (int i = 0; i < expected.Length; i++)
        {
            Assert.That(actual[i].randomSeed, Is.EqualTo(expected[i].randomSeed));
            Assert.That(Vector3.Distance(actual[i].position, expected[i].position), Is.LessThan(1e-5f));
            Assert.That(actual[i].remainingLifetime, Is.EqualTo(expected[i].remainingLifetime).Within(1e-5f));
        }
    }

    private static BuiltInOceanProfile[] ProfilesByIntensity() =>
        new[] { BuiltInOceanProfile.CrystalShallows, BuiltInOceanProfile.GoldenCinematic, BuiltInOceanProfile.NordicStorm };

    private static void Bind(Object component, params (string name, Object value)[] fields)
    {
        using var serialized = new SerializedObject(component);
        foreach (var field in fields)
            serialized.FindProperty(field.name).objectReferenceValue = field.value;
        serialized.ApplyModifiedPropertiesWithoutUndo();
    }

    private static void AssertVectorFinite(Vector3 value) =>
        Assert.That(float.IsFinite(value.x) && float.IsFinite(value.y) && float.IsFinite(value.z), Is.True);

    private T Track<T>(T asset) where T : Object
    {
        transientAssets.Add(asset);
        return asset;
    }
}
