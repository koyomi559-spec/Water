using UnityEngine;
using UnityEngine.Experimental.Rendering;
using UnityEngine.Rendering;

namespace Water.Ocean
{
    [ExecuteAlways, DisallowMultipleComponent]
    public sealed class OceanCapillaryBaker : MonoBehaviour
    {
        private const int Resolution = 128;
        private const int SliceCount = 32;
        private const int TileGroups = Resolution / 8;
        private const GraphicsFormat ArrayFormat = GraphicsFormat.R16G16B16A16_SFloat;
        private const GraphicsFormat ComplexFormat = GraphicsFormat.R32G32B32A32_SFloat;
        private const GraphicsFormat DispersionFormat = GraphicsFormat.R32_SFloat;

        private static readonly int ArrayId = Shader.PropertyToID("_OceanCapillaryArray");
        private static readonly int ArrayParamsId = Shader.PropertyToID("_OceanCapillaryArrayParams");
        private static readonly int PatchLengthId = Shader.PropertyToID("_PatchLength");
        private static readonly int LoopPeriodId = Shader.PropertyToID("_LoopPeriod");
        private static readonly int ReferenceWindSpeedId = Shader.PropertyToID("_ReferenceWindSpeed");
        private static readonly int SlopeScaleId = Shader.PropertyToID("_SlopeScale");
        private static readonly int SeedId = Shader.PropertyToID("_Seed");
        private static readonly int SliceCountId = Shader.PropertyToID("_SliceCount");
        private static readonly int SliceTimeId = Shader.PropertyToID("_SliceTime");
        private static readonly int SliceIndexId = Shader.PropertyToID("_SliceIndex");
        private static readonly int SpectrumInId = Shader.PropertyToID("_SpectrumIn");
        private static readonly int SpectrumOutId = Shader.PropertyToID("_SpectrumOut");
        private static readonly int DispersionInId = Shader.PropertyToID("_DispersionIn");
        private static readonly int DispersionOutId = Shader.PropertyToID("_DispersionOut");
        private static readonly int IfftInputId = Shader.PropertyToID("_IfftInput");
        private static readonly int IfftOutputId = Shader.PropertyToID("_IfftOutput");
        private static readonly int ArrayOutId = Shader.PropertyToID("_CapillaryArrayOut");

        [SerializeField] private ComputeShader capillaryBakeCompute;
        [SerializeField] private bool enableCapillaryArray = true;
        [SerializeField, Range(0.4f, 4.0f)] private float patchLength = 1.05f;
        [SerializeField, Range(0.5f, 8.0f)] private float loopPeriod = 1.8f;
        [SerializeField, Range(2.0f, 25.0f)] private float referenceWindSpeed = 10.0f;
        [SerializeField, Range(0.1f, 3.0f)] private float slopeScale = 1.0f;
        [SerializeField] private int seed = 13371;

        private RenderTexture capillaryArray;
        private bool bakeRequested;

        public RenderTexture CapillaryArray => capillaryArray;
        public bool IsBaked => capillaryArray != null && capillaryArray.IsCreated();

        private void OnEnable() => BakeNow();
        private void OnDisable() => ClearGlobals();
        private void OnDestroy() => ClearGlobals();
        private void OnValidate() => bakeRequested = true;

        private void Update()
        {
            if (bakeRequested)
                BakeNow();
        }

        [ContextMenu("Bake Capillary Array")]
        private void BakeFromInspector() => BakeNow();

        public bool BakeNow()
        {
            bakeRequested = false;
            if (!CanBake())
            {
                ClearGlobals();
                return false;
            }

            float length = Mathf.Clamp(patchLength, 0.4f, 4.0f);
            float period = Mathf.Clamp(loopPeriod, 0.5f, 8.0f);
            RenderTexture next = null;
            RenderTexture spectrum = null;
            RenderTexture packed = null;
            RenderTexture dispersion = null;
            RenderTexture slice = null;
            try
            {
                next = CreateTexture(ArrayFormat, "_OceanCapillaryArray", isArray: true);
                spectrum = CreateTexture(ComplexFormat, "Capillary Spectrum / IFFT Scratch");
                packed = CreateTexture(ComplexFormat, "Capillary Packed Spectrum");
                dispersion = CreateTexture(DispersionFormat, "Capillary Dispersion");
                slice = CreateTexture(ComplexFormat, "Capillary Packed Slice");

                // D3D11 UAVs require allocated native textures before recording any dispatch.
                if (!next.Create() || !spectrum.Create() || !packed.Create() || !dispersion.Create() || !slice.Create())
                    return false;

                ExecuteBake(length, period, spectrum, packed, dispersion, slice, next);
                next.GenerateMips();

                RenderTexture previous = capillaryArray;
                Shader.SetGlobalTexture(ArrayId, next);
                Shader.SetGlobalVector(ArrayParamsId, new Vector4(1f, 1f / length, 1f / period, SliceCount));
                capillaryArray = next;
                next = null;
                ReleaseTexture(previous);
                return true;
            }
            finally
            {
                ReleaseTexture(slice);
                ReleaseTexture(dispersion);
                ReleaseTexture(packed);
                ReleaseTexture(spectrum);
                ReleaseTexture(next);
            }
        }

        public void ClearGlobals()
        {
            bakeRequested = false;
            if (capillaryArray != null && Shader.GetGlobalTexture(ArrayId) == capillaryArray)
            {
                Shader.SetGlobalVector(ArrayParamsId, Vector4.zero);
                Shader.SetGlobalTexture(ArrayId, null);
            }

            ReleaseTexture(capillaryArray);
            capillaryArray = null;
        }

        private bool CanBake()
        {
            return enableCapillaryArray && isActiveAndEnabled && gameObject.scene.IsValid()
                && capillaryBakeCompute != null && SystemInfo.supportsComputeShaders && SystemInfo.supports2DArrayTextures
                && SystemInfo.IsFormatSupported(ArrayFormat, FormatUsage.LoadStore)
                && SystemInfo.IsFormatSupported(ArrayFormat, FormatUsage.Render)
                && SystemInfo.IsFormatSupported(ArrayFormat, FormatUsage.Linear)
                && SystemInfo.IsFormatSupported(ComplexFormat, FormatUsage.LoadStore)
                && SystemInfo.IsFormatSupported(DispersionFormat, FormatUsage.LoadStore);
        }

        private void ExecuteBake(float length, float period, RenderTexture spectrum, RenderTexture packed,
            RenderTexture dispersion, RenderTexture slice, RenderTexture output)
        {
            ComputeShader compute = capillaryBakeCompute;
            int init = compute.FindKernel("CS_InitCapillarySpectrum");
            int pack = compute.FindKernel("CS_PackCapillaryConjugate");
            int update = compute.FindKernel("CS_UpdateCapillarySlice");
            int horizontal = compute.FindKernel("CS_HorizontalIFFT128");
            int vertical = compute.FindKernel("CS_VerticalIFFT128");
            int write = compute.FindKernel("CS_WriteCapillarySlice");

            using (var commands = new CommandBuffer { name = "Bake Ocean Capillary Array" })
            {
                commands.SetComputeFloatParam(compute, PatchLengthId, length);
                commands.SetComputeFloatParam(compute, LoopPeriodId, period);
                commands.SetComputeFloatParam(compute, ReferenceWindSpeedId, Mathf.Clamp(referenceWindSpeed, 2.0f, 25.0f));
                commands.SetComputeFloatParam(compute, SlopeScaleId, Mathf.Clamp(slopeScale, 0.1f, 3.0f));
                commands.SetComputeIntParam(compute, SeedId, seed);
                commands.SetComputeIntParam(compute, SliceCountId, SliceCount);

                commands.SetComputeTextureParam(compute, init, SpectrumOutId, spectrum);
                commands.SetComputeTextureParam(compute, init, DispersionOutId, dispersion);
                commands.DispatchCompute(compute, init, TileGroups, TileGroups, 1);
                commands.SetComputeTextureParam(compute, pack, SpectrumInId, spectrum);
                commands.SetComputeTextureParam(compute, pack, SpectrumOutId, packed);
                commands.DispatchCompute(compute, pack, TileGroups, TileGroups, 1);

                commands.SetComputeTextureParam(compute, update, SpectrumInId, packed);
                commands.SetComputeTextureParam(compute, update, DispersionInId, dispersion);
                commands.SetComputeTextureParam(compute, update, IfftOutputId, slice);
                // The unpacked spectrum is no longer needed and can hold the horizontal pass.
                commands.SetComputeTextureParam(compute, horizontal, IfftInputId, slice);
                commands.SetComputeTextureParam(compute, horizontal, IfftOutputId, spectrum);
                commands.SetComputeTextureParam(compute, vertical, IfftInputId, spectrum);
                commands.SetComputeTextureParam(compute, vertical, IfftOutputId, slice);
                commands.SetComputeTextureParam(compute, write, IfftInputId, slice);
                commands.SetComputeTextureParam(compute, write, ArrayOutId, output, 0);

                for (int index = 0; index < SliceCount; index++)
                {
                    commands.SetComputeFloatParam(compute, SliceTimeId, period * index / SliceCount);
                    commands.DispatchCompute(compute, update, TileGroups, TileGroups, 1);
                    commands.DispatchCompute(compute, horizontal, Resolution, 1, 1);
                    commands.DispatchCompute(compute, vertical, Resolution, 1, 1);
                    commands.SetComputeIntParam(compute, SliceIndexId, index);
                    commands.DispatchCompute(compute, write, TileGroups, TileGroups, 1);
                }

                Graphics.ExecuteCommandBuffer(commands);
            }
        }

        private static RenderTexture CreateTexture(GraphicsFormat format, string textureName, bool isArray = false)
        {
            var descriptor = new RenderTextureDescriptor(Resolution, Resolution, format, 0)
            {
                dimension = isArray ? TextureDimension.Tex2DArray : TextureDimension.Tex2D,
                volumeDepth = isArray ? SliceCount : 1,
                msaaSamples = 1,
                enableRandomWrite = true,
                useMipMap = isArray,
                autoGenerateMips = false,
                mipCount = isArray ? 8 : 1
            };
            return new RenderTexture(descriptor)
            {
                name = textureName,
                hideFlags = HideFlags.HideAndDontSave,
                filterMode = isArray ? FilterMode.Trilinear : FilterMode.Point,
                wrapMode = TextureWrapMode.Repeat,
                anisoLevel = isArray ? 8 : 0
            };
        }

        private static void ReleaseTexture(RenderTexture texture)
        {
            if (texture == null)
                return;

            texture.Release();
            if (Application.isPlaying)
                Destroy(texture);
            else
                DestroyImmediate(texture);
        }
    }
}
