using System.Collections.Generic;
using UnityEngine;
using UnityEngine.Rendering;
using UnityEngine.Rendering.Universal;

namespace Water.Ocean
{
    [ExecuteAlways]
    [DisallowMultipleComponent]
    public sealed class OceanPlanarReflection : MonoBehaviour
    {
        private static readonly int PlanarReflectionTexId = Shader.PropertyToID("_OceanPlanarReflectionTex");
        private static readonly int PlanarReflectionParamsId = Shader.PropertyToID("_OceanPlanarReflectionParams");
        private static bool s_IsRenderingPlanarReflection;

        [SerializeField] private Transform planeTransform;
        [SerializeField] private float planeHeightOffset = 0f;
        [SerializeField] private float clipPlaneOffset = 0.07f;
        [SerializeField, Range(0.25f, 1f)] private float resolutionScale = 0.5f;
        [SerializeField, Min(64)] private int maxResolution = 1280;
        [SerializeField] private int rendererIndex = -1;
        [SerializeField] private bool renderShadows = false;
        [SerializeField] private bool allowHDR = true;
        [SerializeField] private bool renderInSceneView = true;
        [SerializeField] private LayerMask reflectionMask = ~(1 << 4);
        [SerializeField] private Renderer[] excludedRenderers;
        [SerializeField, Min(0f)] private float reflectionFarClip = 0f;

        private readonly Dictionary<int, RenderTexture> reflectionTextures = new Dictionary<int, RenderTexture>();
        private readonly List<Renderer> temporarilyHiddenRenderers = new List<Renderer>();
        private Camera reflectionCamera;
        private UniversalAdditionalCameraData additionalData;
        private MeshRenderer oceanRenderer;
        private int appliedRendererIndex = -1;
        private int waterLayer;

        public static bool IsRenderingPlanarReflection => s_IsRenderingPlanarReflection;
        public RenderTexture ActiveReflectionTexture { get; private set; }

        public static void ClearGlobalReflection()
        {
            Shader.SetGlobalTexture(PlanarReflectionTexId, null);
            Shader.SetGlobalVector(PlanarReflectionParamsId, Vector4.zero);
        }

        public static Matrix4x4 CalculateReflectionMatrix(Vector3 planePosition, Vector3 planeNormal)
        {
            Vector3 n = planeNormal.normalized;
            float d = -Vector3.Dot(n, planePosition);
            Matrix4x4 matrix = Matrix4x4.identity;
            for (int row = 0; row < 3; row++)
            {
                for (int column = 0; column < 3; column++)
                    matrix[row, column] -= 2f * n[row] * n[column];

                matrix[row, 3] = -2f * d * n[row];
            }

            return matrix;
        }

        public static Vector4 CalculateCameraSpacePlane(Matrix4x4 worldToCameraMatrix, Vector3 planePosition,
            Vector3 planeNormal, float sideSign, float clipPlaneOffset)
        {
            Vector3 offsetPosition = planePosition + planeNormal * clipPlaneOffset;
            Vector3 cameraPosition = worldToCameraMatrix.MultiplyPoint(offsetPosition);
            Vector3 cameraNormal = worldToCameraMatrix.MultiplyVector(planeNormal).normalized * sideSign;
            return new Vector4(cameraNormal.x, cameraNormal.y, cameraNormal.z,
                -Vector3.Dot(cameraPosition, cameraNormal));
        }

        public static Vector2Int ComputeTargetResolution(int sourceWidth, int sourceHeight, float scale, int maxDimension)
        {
            sourceWidth = Mathf.Max(1, sourceWidth);
            sourceHeight = Mathf.Max(1, sourceHeight);
            float targetScale = Mathf.Min(scale, (float)Mathf.Max(16, maxDimension) / Mathf.Max(sourceWidth, sourceHeight));
            return new Vector2Int(Mathf.Max(16, Mathf.RoundToInt(sourceWidth * targetScale)),
                Mathf.Max(16, Mathf.RoundToInt(sourceHeight * targetScale)));
        }

        private void OnEnable()
        {
            oceanRenderer = GetComponent<MeshRenderer>();
            waterLayer = LayerMask.NameToLayer("Water");
            RenderPipelineManager.beginCameraRendering += OnBeginCameraRendering;
        }

        private void OnDisable()
        {
            ReleaseResources();
        }

        private void OnDestroy()
        {
            ReleaseResources();
        }

        private void OnBeginCameraRendering(ScriptableRenderContext context, Camera sourceCamera)
        {
            if (s_IsRenderingPlanarReflection || sourceCamera == null || sourceCamera == reflectionCamera
                || (sourceCamera.cameraType != CameraType.Game
                    && !(renderInSceneView && sourceCamera.cameraType == CameraType.SceneView)))
                return;

            Vector3 planePosition = (planeTransform != null ? planeTransform.position : transform.position)
                + Vector3.up * planeHeightOffset;
            if (sourceCamera.orthographic
                || sourceCamera.transform.position.y <= planePosition.y + Mathf.Max(0.05f, clipPlaneOffset))
            {
                ActiveReflectionTexture = null;
                ClearGlobalReflection();
                return;
            }

            RenderTexture target = GetReflectionTexture(sourceCamera);
            if (target == null)
            {
                ActiveReflectionTexture = null;
                ClearGlobalReflection();
                return;
            }

            ConfigureReflectionCamera(sourceCamera, target, planePosition);

            bool previousInvertCulling = GL.invertCulling;
            bool rendered = false;
            float inverseWidth = 1f / target.width;
            float inverseHeight = 1f / target.height;
            try
            {
                s_IsRenderingPlanarReflection = true;
                if (excludedRenderers != null)
                {
                    foreach (Renderer renderer in excludedRenderers)
                        HideRenderer(renderer);
                }

                HideRenderer(oceanRenderer);
                Shader.SetGlobalVector(PlanarReflectionParamsId, new Vector4(0f, inverseWidth, inverseHeight, 1f));
                GL.invertCulling = true;
#pragma warning disable CS0618 // URP 14's standalone render path avoids re-entering SRP callbacks.
                UniversalRenderPipeline.RenderSingleCamera(context, reflectionCamera);
#pragma warning restore CS0618
                rendered = true;
            }
            finally
            {
                GL.invertCulling = previousInvertCulling;
                foreach (Renderer renderer in temporarilyHiddenRenderers)
                {
                    if (renderer != null)
                        renderer.enabled = true;
                }

                temporarilyHiddenRenderers.Clear();
                s_IsRenderingPlanarReflection = false;
                if (!rendered)
                {
                    ActiveReflectionTexture = null;
                    ClearGlobalReflection();
                }
            }

            ActiveReflectionTexture = target;
            Shader.SetGlobalTexture(PlanarReflectionTexId, target);
            Shader.SetGlobalVector(PlanarReflectionParamsId, new Vector4(1f, inverseWidth, inverseHeight, 0f));
        }

        private void HideRenderer(Renderer renderer)
        {
            // Track only transitions. Duplicate entries and already disabled renderers need no restoration.
            if (renderer == null || !renderer.enabled)
                return;

            temporarilyHiddenRenderers.Add(renderer);
            renderer.enabled = false;
        }

        private RenderTexture GetReflectionTexture(Camera sourceCamera)
        {
            Vector2Int size = ComputeTargetResolution(sourceCamera.pixelWidth, sourceCamera.pixelHeight,
                resolutionScale, maxResolution);
            RenderTextureFormat format = RenderTextureFormat.ARGB32;
            if (allowHDR)
            {
                if (SystemInfo.SupportsRenderTextureFormat(RenderTextureFormat.DefaultHDR))
                    format = RenderTextureFormat.DefaultHDR;
                else if (SystemInfo.SupportsRenderTextureFormat(RenderTextureFormat.RGB111110Float))
                    format = RenderTextureFormat.RGB111110Float;
            }

            var descriptor = new RenderTextureDescriptor(size.x, size.y, format, 16)
            {
                msaaSamples = 1,
                useMipMap = false,
                autoGenerateMips = false
            };
            int cameraId = sourceCamera.GetInstanceID();
            if (reflectionTextures.TryGetValue(cameraId, out RenderTexture target))
            {
                if (target.width == size.x && target.height == size.y && target.graphicsFormat == descriptor.graphicsFormat)
                    return target.IsCreated() || target.Create() ? target : null;

                if (reflectionCamera != null && reflectionCamera.targetTexture == target)
                    reflectionCamera.targetTexture = null;

                ReleaseTexture(target);
                reflectionTextures.Remove(cameraId);
            }

            target = new RenderTexture(descriptor)
            {
                name = "Ocean Planar Reflection",
                hideFlags = HideFlags.HideAndDontSave,
                filterMode = FilterMode.Bilinear,
                wrapMode = TextureWrapMode.Clamp
            };
            if (!target.Create())
            {
                ReleaseTexture(target);
                return null;
            }

            reflectionTextures.Add(cameraId, target);
            return target;
        }

        private void ConfigureReflectionCamera(Camera sourceCamera, RenderTexture target, Vector3 planePosition)
        {
            // A fresh camera uses the pipeline default when an explicit renderer override is removed.
            if (reflectionCamera == null || (rendererIndex < 0 && appliedRendererIndex >= 0))
            {
                ReleaseCamera();
                var cameraObject = new GameObject("Ocean Planar Reflection Camera") { hideFlags = HideFlags.HideAndDontSave };
                reflectionCamera = cameraObject.AddComponent<Camera>();
                reflectionCamera.enabled = false;
                reflectionCamera.cameraType = CameraType.Game;
                reflectionCamera.hideFlags = HideFlags.HideAndDontSave;
                reflectionCamera.allowMSAA = false;
                reflectionCamera.useOcclusionCulling = false;
                reflectionCamera.forceIntoRenderTexture = true;
                reflectionCamera.depthTextureMode = DepthTextureMode.None;

                additionalData = cameraObject.AddComponent<UniversalAdditionalCameraData>();
                additionalData.renderType = CameraRenderType.Base;
                additionalData.renderPostProcessing = false;
                additionalData.requiresColorOption = CameraOverrideOption.Off;
                additionalData.requiresDepthOption = CameraOverrideOption.Off;
                additionalData.antialiasing = AntialiasingMode.None;
                additionalData.allowXRRendering = false;
                additionalData.stopNaN = false;
                additionalData.volumeLayerMask = 0;
            }

            if (rendererIndex >= 0 && rendererIndex != appliedRendererIndex)
            {
                additionalData.SetRenderer(rendererIndex);
                appliedRendererIndex = rendererIndex;
            }

            additionalData.renderShadows = renderShadows;
            reflectionCamera.targetTexture = target;
            reflectionCamera.aspect = sourceCamera.aspect;
            reflectionCamera.nearClipPlane = sourceCamera.nearClipPlane;
            reflectionCamera.farClipPlane = reflectionFarClip > 0f
                ? Mathf.Min(sourceCamera.farClipPlane, reflectionFarClip) : sourceCamera.farClipPlane;
            reflectionCamera.clearFlags = sourceCamera.clearFlags;
            reflectionCamera.backgroundColor = sourceCamera.backgroundColor;
            reflectionCamera.usePhysicalProperties = sourceCamera.usePhysicalProperties;
            reflectionCamera.sensorSize = sourceCamera.sensorSize;
            reflectionCamera.lensShift = sourceCamera.lensShift;
            reflectionCamera.gateFit = sourceCamera.gateFit;
            if (sourceCamera.usePhysicalProperties)
                reflectionCamera.focalLength = sourceCamera.focalLength;
            else
                reflectionCamera.fieldOfView = sourceCamera.fieldOfView;

            reflectionCamera.allowHDR = allowHDR;
            reflectionCamera.cullingMask = reflectionMask.value & ~(waterLayer >= 0 ? 1 << waterLayer : 0);

            Matrix4x4 reflectionMatrix = CalculateReflectionMatrix(planePosition, Vector3.up);
            Transform sourceTransform = sourceCamera.transform;
            Vector3 reflectedPosition = reflectionMatrix.MultiplyPoint(sourceTransform.position);
            Quaternion reflectedRotation = Quaternion.LookRotation(reflectionMatrix.MultiplyVector(sourceTransform.forward),
                reflectionMatrix.MultiplyVector(sourceTransform.up));
            reflectionCamera.transform.SetPositionAndRotation(reflectedPosition, reflectedRotation);
            reflectionCamera.worldToCameraMatrix = sourceCamera.worldToCameraMatrix * reflectionMatrix;

            Vector4 clipPlane = CalculateCameraSpacePlane(reflectionCamera.worldToCameraMatrix, planePosition,
                Vector3.up, 1f, clipPlaneOffset);
            reflectionCamera.projectionMatrix = sourceCamera.projectionMatrix;
            Matrix4x4 oblique = reflectionCamera.CalculateObliqueMatrix(clipPlane);
            for (int i = 0; i < 16; i++)
            {
                if (!float.IsFinite(oblique[i]))
                    return;
            }

            reflectionCamera.projectionMatrix = oblique;
        }

        private void ReleaseResources()
        {
            RenderPipelineManager.beginCameraRendering -= OnBeginCameraRendering;
            ActiveReflectionTexture = null;
            ClearGlobalReflection();
            ReleaseCamera();
            foreach (RenderTexture target in reflectionTextures.Values)
                ReleaseTexture(target);

            reflectionTextures.Clear();
        }

        private void ReleaseCamera()
        {
            if (reflectionCamera != null)
            {
                reflectionCamera.targetTexture = null;
                DestroyTransient(reflectionCamera.gameObject);
            }

            reflectionCamera = null;
            additionalData = null;
            appliedRendererIndex = -1;
        }

        private static void ReleaseTexture(RenderTexture target)
        {
            target.Release();
            DestroyTransient(target);
        }

        private static void DestroyTransient(Object resource)
        {
            if (Application.isPlaying)
                Destroy(resource);
            else
                DestroyImmediate(resource);
        }
    }
}
