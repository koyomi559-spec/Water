using UnityEngine;

[ExecuteAlways]
public class InitialSpectrumGenerator : MonoBehaviour
{
    public ComputeShader spectrumShader;

    [Header("Frequency grid")]
    [Range(8, 1024)] public int resolution = 256;
    [Tooltip("Periodic patch length in metres.")]
    [Min(1f)] public float lengthScale = 256f;
    public int seed = 12345;
    [Min(0.001f)] public float gravity = 9.81f;
    [Min(0.01f)] public float depth = 100f;

    [Header("JONSWAP")]
    [Min(0f)] public float scale = 1f;
    [Range(0.0001f, 0.1f)] public float alpha = 0.0081f;
    [Tooltip("Spectral peak angular frequency in radians per second.")]
    [Range(0.1f, 5f)] public float peakOmega = 1.2f;
    [Range(1f, 10f)] public float gamma = 3.3f;

    [Header("Tutorial corrections")]
    [Range(-180f, 180f)] public float directionDegrees = 45f;
    [Range(0f, 1f)] public float spreadBlend = 1f;
    [Range(0f, 1f)] public float swell = 0.3f;
    [Range(0f, 100f)] public float shortWavesFade = 1f;
    [Min(0f)] public float lowCutoff = 0.0001f;
    [Min(0f)] public float highCutoff = 100f;

    [SerializeField, Tooltip("R = real, G = imaginary. B and A start at zero.")]
    private RenderTexture initialSpectrum;
    public RenderTexture InitialSpectrum => initialSpectrum;

    private bool needsRegeneration;

    private void OnEnable() => needsRegeneration = true;
    private void OnValidate() => needsRegeneration = true;

    private void Update()
    {
        if (needsRegeneration && spectrumShader != null)
            Generate();
    }

    [ContextMenu("Regenerate Initial Spectrum")]
    public void Generate()
    {
        needsRegeneration = false;
        if (spectrumShader == null)
        {
            Debug.LogError("Assign InitialSpectrum.compute before generating the spectrum.", this);
            return;
        }
        if (!SystemInfo.supportsComputeShaders ||
            !SystemInfo.SupportsRandomWriteOnRenderTextureFormat(RenderTextureFormat.ARGBFloat))
        {
            Debug.LogError("This device requires Compute Shader and ARGBFloat random-write support.", this);
            return;
        }

        float[] parameters = { lengthScale, gravity, depth, scale, alpha, peakOmega, gamma,
            directionDegrees, spreadBlend, swell, shortWavesFade, lowCutoff, highCutoff };
        foreach (float value in parameters)
        {
            if (float.IsNaN(value) || float.IsInfinity(value))
            {
                Debug.LogError("Spectrum parameters must be finite numbers.", this);
                return;
            }
        }

        resolution = Mathf.Clamp(Mathf.ClosestPowerOfTwo(resolution), 8, 1024);
        lengthScale = Mathf.Clamp(lengthScale, 1f, 100000f);
        gravity = Mathf.Clamp(gravity, 0.001f, 100f);
        depth = Mathf.Clamp(depth, 0.01f, 100000f);
        scale = Mathf.Clamp(scale, 0f, 10000f);
        alpha = Mathf.Clamp(alpha, 0.0001f, 0.1f);
        peakOmega = Mathf.Clamp(peakOmega, 0.1f, 5f);
        gamma = Mathf.Clamp(gamma, 1f, 10f);
        spreadBlend = Mathf.Clamp01(spreadBlend);
        swell = Mathf.Clamp01(swell);
        shortWavesFade = Mathf.Clamp(shortWavesFade, 0f, 100f);
        lowCutoff = Mathf.Max(0f, lowCutoff);
        highCutoff = Mathf.Max(lowCutoff, highCutoff);

        int kernel = spectrumShader.FindKernel("CS_InitializeSpectrum");
        if (initialSpectrum == null || initialSpectrum.width != resolution || !initialSpectrum.IsCreated())
        {
            ReleaseTexture();
            initialSpectrum = new RenderTexture(resolution, resolution, 0,
                RenderTextureFormat.ARGBFloat, RenderTextureReadWrite.Linear)
            {
                name = "Initial Spectrum (R real, G imaginary)",
                hideFlags = HideFlags.HideAndDontSave,
                enableRandomWrite = true,
                filterMode = FilterMode.Point,
                wrapMode = TextureWrapMode.Repeat,
                useMipMap = false
            };
            if (!initialSpectrum.Create())
            {
                ReleaseTexture();
                Debug.LogError("Could not create the initial spectrum texture.", this);
                return;
            }
        }

        spectrumShader.SetInt("_Resolution", resolution);
        spectrumShader.SetInt("_Seed", seed);
        spectrumShader.SetFloat("_LengthScale", lengthScale);
        spectrumShader.SetFloat("_Gravity", gravity);
        spectrumShader.SetFloat("_Depth", depth);
        spectrumShader.SetFloat("_Scale", scale);
        spectrumShader.SetFloat("_Alpha", alpha);
        spectrumShader.SetFloat("_PeakOmega", peakOmega);
        spectrumShader.SetFloat("_Gamma", gamma);
        spectrumShader.SetFloat("_Direction", directionDegrees * Mathf.Deg2Rad);
        spectrumShader.SetFloat("_SpreadBlend", spreadBlend);
        spectrumShader.SetFloat("_Swell", swell);
        spectrumShader.SetFloat("_ShortWavesFade", shortWavesFade);
        spectrumShader.SetFloat("_LowCutoff", lowCutoff);
        spectrumShader.SetFloat("_HighCutoff", highCutoff);
        spectrumShader.SetTexture(kernel, "_InitialSpectrum", initialSpectrum);
        spectrumShader.GetKernelThreadGroupSizes(kernel, out uint threadsX, out uint threadsY, out _);
        spectrumShader.Dispatch(kernel, Mathf.CeilToInt(resolution / (float)threadsX),
            Mathf.CeilToInt(resolution / (float)threadsY), 1);
    }

    private void OnDisable() => ReleaseTexture();

    private void ReleaseTexture()
    {
        if (initialSpectrum == null)
            return;
        initialSpectrum.Release();
        if (Application.isPlaying)
            Destroy(initialSpectrum);
        else
            DestroyImmediate(initialSpectrum);
        initialSpectrum = null;
    }
}
