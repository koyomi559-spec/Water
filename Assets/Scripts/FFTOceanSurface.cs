using System.Collections.Generic;
using UnityEngine;
using UnityEngine.Experimental.Rendering;
using UnityEngine.Rendering;
using Water.Ocean;

/// <summary>
/// FFT 海洋表面网格与四波段材质绑定控制器。
/// <para>
/// 职责：
/// 1. 程序化生成一个“近密远疏”的极坐标径向海面网格（围绕相机展开，兼顾近处波浪细节与远处海平线覆盖）。
/// 2. 在 SRP 相机渲染前将网格中心跟随相机水平位置移动（保持世界坐标波浪相位连续），并同步更新渲染包围盒。
/// 3. 通过 MaterialPropertyBlock 将最多 4 个 InitialSpectrumGenerator 生成的位移图、坡度/泡沫图及平铺参数绑定给 FFTOcean.shader。
/// </para>
/// </summary>
[ExecuteAlways]
[RequireComponent(typeof(MeshFilter), typeof(MeshRenderer))]
public sealed class FFTOceanSurface : MonoBehaviour
{
    /// <summary>支持叠加的海洋频段数量上限（4 层多尺度级联波浪）。</summary>
    private const int BandCount = 4;

    private static readonly List<FFTOceanSurface> activeSurfaces = new List<FFTOceanSurface>();

    internal static IReadOnlyList<FFTOceanSurface> ActiveSurfaces => activeSurfaces;
    internal MeshRenderer CachedMeshRenderer => meshRenderer;
    internal bool HasOceanMesh => oceanMesh != null;

    private const float MinimumWaveHeightScale = 0.35f;

    /// <summary>径向网格指数拉伸系数：越大则近处顶点越密、远处跨度增长越快。</summary>
    private const float GridFalloff = 5.5f;

    /// <summary>海面渲染包围盒的竖直高度（米），需大于最大波峰波谷差以防视锥剔除误裁切。</summary>
    private const float VerticalBounds = 64f;

    // 预缓存 Shader 中 4 层位移图属性 ID，避免每帧字符串哈希查找
    private static readonly int[] DisplacementIds =
    {
        Shader.PropertyToID("_OceanDisplacement0"), Shader.PropertyToID("_OceanDisplacement1"),
        Shader.PropertyToID("_OceanDisplacement2"), Shader.PropertyToID("_OceanDisplacement3")
    };

    // 预缓存 Shader 中 4 层坡度与泡沫图属性 ID
    private static readonly int[] SlopeIds =
    {
        Shader.PropertyToID("_OceanSlope0"), Shader.PropertyToID("_OceanSlope1"),
        Shader.PropertyToID("_OceanSlope2"), Shader.PropertyToID("_OceanSlope3")
    };

    /// <summary>Shader 属性 ID：四波段空间平铺倒数（1 / lengthScale）。</summary>
    private static readonly int TilingId = Shader.PropertyToID("_BandTiling");

    /// <summary>Shader 属性 ID：四波段半纹素 UV 偏移（0.5 / resolution），用于对齐 IFFT 零点。</summary>
    private static readonly int TexelOffsetId = Shader.PropertyToID("_BandTexelOffset");

    /// <summary>Shader 属性 ID：四波段混合权重。</summary>
    private static readonly int WeightId = Shader.PropertyToID("_BandWeight");

    /// <summary>Shader 属性 ID：径向网格跟随相机的世界中心坐标（XZ 随相机，Y 为海平面高度）。</summary>
    private static readonly int GridCenterId = Shader.PropertyToID("_GridCenter");

    internal static readonly int SimulationTimeId = Shader.PropertyToID("_OceanSimulationTime");
    private static readonly int WindDirectionId = Shader.PropertyToID("_OceanWindDirection");
    private static readonly int MainDisplacementId = Shader.PropertyToID("_OceanMainDisplacementTex");
    private static readonly int MainWaveParamsId = Shader.PropertyToID("_OceanMainWaveParams");
    private static readonly int WaveHeightScaleId = Shader.PropertyToID("_OceanWaveHeightScale");
    private static readonly int CausticsTextureId = Shader.PropertyToID("_OceanCausticsTex");
    private static readonly int CausticsParamsId = Shader.PropertyToID("_OceanCausticsParams");
    private static readonly int CausticsSlopeId = Shader.PropertyToID("_CausticsSlopeTex");
    private static readonly int CausticsAccumId = Shader.PropertyToID("_CausticsAccum");
    private static readonly int CausticsOutputId = Shader.PropertyToID("_CausticsOut");
    private static readonly int CausticsFocusDepthId = Shader.PropertyToID("_CausticsFocusDepth");
    private static readonly int CausticsSlopeScaleId = Shader.PropertyToID("_CausticsSlopeScale");
    private static readonly int CausticsPatchLengthId = Shader.PropertyToID("_CausticsPatchLength");
    private const int CausticsSize = 256;
    private const int CausticsGroups = CausticsSize / 8;
    private const GraphicsFormat CausticsFormat = GraphicsFormat.R16_SFloat;

    private static FFTOceanSurface sharedGlobalsOwner;

    /// <summary>海面径向网格跟随的 Game 主相机；留空时自动回退到 Camera.main（SceneView 渲染时也保持锁定该主相机，便于在 Scene View 观察网格与 LOD）。</summary>
    [SerializeField] private Camera viewCamera;

    /// <summary>引用的 4 个多尺度频谱生成器组件（通常从大尺度涌浪到小尺度碎浪排列）。</summary>
    [SerializeField] private InitialSpectrumGenerator[] bands = new InitialSpectrumGenerator[BandCount];

    internal IReadOnlyList<InitialSpectrumGenerator> Bands => bands;

    /// <summary>控制 4 个频段贡献比例的权重向量（xyzw 分别对应 Band 0~3，设为 0 可单独屏蔽某层）。</summary>
    [SerializeField] private Vector4 bandWeights = Vector4.one;
    [SerializeField] private OceanSpectrumPreset spectrumPreset;

    public OceanSpectrumPreset SpectrumPreset { get => spectrumPreset; set => spectrumPreset = value; }
    public Vector4 BandWeights { get => bandWeights; set => SetBandWeights(value); }

    private void SetBandWeights(Vector4 weights)
    {
        bandWeights = Vector4.Max(weights, Vector4.zero);
    }

    /// <summary>径向网格的同心圆环数量（决定径向细分密度）。</summary>
    [SerializeField, Range(32, 300)] private int rings = 192;

    /// <summary>径向网格的方位角扇区数量（决定圆周方向细分密度）。</summary>
    [SerializeField, Range(32, 384)] private int sectors = 256;

    /// <summary>海面径向网格覆盖的最大外圈半径（米）。</summary>
    [SerializeField, Min(100f)] private float radius = 1200f;

    /// <summary>缓存同物体上的 MeshFilter 组件，用于挂载程序化生成的海面网格。</summary>
    private MeshFilter meshFilter;

    /// <summary>缓存同物体上的 MeshRenderer 组件，用于提交包围盒与 MaterialPropertyBlock。</summary>
    private MeshRenderer meshRenderer;

    /// <summary>独立维护的材质属性块，避免修改共享材质资产导致场景变脏或破坏实例化。</summary>
    private MaterialPropertyBlock properties;

    /// <summary>当前程序化生成的径向海面 Mesh 实例。</summary>
    private Mesh oceanMesh;

    /// <summary>记录当前已生成网格对应的 rings 和 sectors，用于判断是否真正需要重建网格。</summary>
    private int builtRings, builtSectors;

    /// <summary>记录当前已生成网格对应的 radius，避免修改无关参数（如权重）时误重建网格。</summary>
    private float builtRadius;

    /// <summary>网格中心 XZ 吸附步长（基于内环半径，防止相机微抖动引发远环顶点游泳）。</summary>
    private float builtInnerSnapStep;

    /// <summary>标记材质属性块是否已至少完整提交过一次。</summary>
    private bool propertiesApplied;

    /// <summary>记录上一次提交给 Shader 的中心位置、平铺、半纹素偏移和权重，用于脏检查跳过重复提交。</summary>
    private Vector4 appliedCenter, appliedTiling, appliedTexelOffset, appliedWeights;

    /// <summary>记录上一次已绑定的 4 张位移贴图引用，避免每帧重复 SetTexture。</summary>
    private readonly Texture[] boundDisplacements = new Texture[BandCount];

    /// <summary>记录上一次已绑定的 4 张坡度/泡沫贴图引用。</summary>
    private readonly Texture[] boundSlopes = new Texture[BandCount];

    [SerializeField] private ComputeShader causticsCompute;
    [SerializeField, Range(0.5f, 6.0f)] private float causticsFocusDepth = 2.2f;
    [SerializeField, Range(0.25f, 3.0f)] private float causticsSlopeScale = 1.0f;
    [SerializeField] private bool enablePhysicalCaustics = true;

    public ComputeShader CausticsCompute
    {
        get => causticsCompute;
        set => causticsCompute = value;
    }

    public RenderTexture CausticsTexture => causticsTexture;
    public bool HasPhysicalCaustics => causticsTexture != null && causticsTexture.IsCreated();

    private RenderTexture causticsTexture;
    private ComputeBuffer causticsAccumBuffer;
    private ComputeShader cachedCausticsCompute;
    private int clearCausticsKernel, splatCausticsKernel, resolveCausticsKernel;
    private RenderTexture causticsSourceSlope;
    private double causticsSourceTime;
    private Vector3 causticsSourceSettings;

    /// <summary>
    /// 组件启用时缓存渲染组件、准备属性块，并强制下一帧完整同步一次材质属性。
    /// </summary>
    private void OnEnable()
    {
        meshFilter = GetComponent<MeshFilter>();
        meshRenderer = GetComponent<MeshRenderer>();
        properties ??= new MaterialPropertyBlock();
        propertiesApplied = false;
        if (spectrumPreset != null)
            BandWeights = spectrumPreset.bandWeights;
        if (!activeSurfaces.Contains(this))
            activeSurfaces.Add(this);
        RenderPipelineManager.beginCameraRendering += OnBeginCameraRendering;
    }

    private void OnBeginCameraRendering(ScriptableRenderContext context, Camera renderingCamera)
    {
        if (renderingCamera == null || renderingCamera.cameraType == CameraType.Preview)
            return;

        Camera targetCamera = viewCamera != null ? viewCamera : Camera.main;
        EnsureGridMesh();
        UpdateOceanProperties(targetCamera);
    }

    /// <summary>显式刷新径向网格、包围盒与四波段材质绑定。</summary>
    public void RefreshSurfaceNow(Camera overrideCamera = null)
    {
        if (!isActiveAndEnabled)
            return;

        EnsureGridMesh();
        Camera targetCamera = overrideCamera != null ? overrideCamera : (viewCamera != null ? viewCamera : Camera.main);
        UpdateOceanProperties(targetCamera);
    }

    /// <summary>没有 SRP 回调时也能初始化网格。</summary>
    private void LateUpdate()
    {
        if (oceanMesh == null || GraphicsSettings.currentRenderPipeline == null)
            EnsureGridMesh();
    }

    /// <summary>
    /// 检查径向网格几何参数是否变化；仅当网格为空或 rings/sectors/radius 真正改变时才重建 Mesh。
    /// </summary>
    private void EnsureGridMesh()
    {
        int ringCount = Mathf.Clamp(rings, 32, 300);
        int sectorCount = Mathf.Clamp(sectors, 32, 384);
        float outerRadius = Mathf.Max(100f, radius);
        if (oceanMesh != null && builtRings == ringCount && builtSectors == sectorCount && builtRadius.Equals(outerRadius))
            return;

        ReleaseMesh();
        oceanMesh = CreateGrid(ringCount, sectorCount, outerRadius);
        meshFilter.sharedMesh = oceanMesh;
        builtRings = ringCount;
        builtSectors = sectorCount;
        builtRadius = outerRadius;
        float radialScale = outerRadius / (Mathf.Exp(GridFalloff) - 1f);
        float firstRingRadius = radialScale * (Mathf.Exp(GridFalloff / ringCount) - 1f);
        builtInnerSnapStep = Mathf.Max(0.25f, firstRingRadius);
        propertiesApplied = false;
    }

    /// <summary>
    /// 计算海面网格跟随相机的中心点，按脏检查更新渲染包围盒与 MaterialPropertyBlock。
    /// </summary>
    private void UpdateOceanProperties(Camera camera)
    {
        Vector3 rawCenter = camera != null ? camera.transform.position : transform.position;
        float snap = builtInnerSnapStep > 0f ? builtInnerSnapStep : 0.25f;
        float snappedX = Mathf.Round(rawCenter.x / snap) * snap;
        float snappedZ = Mathf.Round(rawCenter.z / snap) * snap;
        float surfaceY = transform.position.y;
        // 仅跟随相机水平位置 XZ（按内环步距整数倍吸附以抑制远环游泳），Y 锁定海平面高度，W 携带网格外圈半径供位移淡出解耦相机远裁面
        Vector4 centerAndRadius = new Vector4(snappedX, surfaceY, snappedZ, builtRadius);
        bool centerChanged = BindVector(GridCenterId, centerAndRadius, ref appliedCenter);
        if (centerChanged)
            meshRenderer.bounds = new Bounds(new Vector3(snappedX, surfaceY, snappedZ), oceanMesh.bounds.size);

        // 仅当网格中心或任意波段绑定发生变更时，才向 MeshRenderer 提交属性块
        if (UpdateBandBindings() || centerChanged)
            meshRenderer.SetPropertyBlock(properties);
        propertiesApplied = true;
    }

    /// <summary>
    /// 遍历 4 个频谱波段，收集就绪波段的贴图与采样参数并写入属性块。
    /// 返回值表示本帧是否有任何贴图或向量参数发生变化。
    /// </summary>
    private bool UpdateBandBindings()
    {
        bool changed = false;
        Vector4 tiling = Vector4.zero, texelOffset = Vector4.zero, weights = Vector4.zero;
        InitialSpectrumGenerator firstReadyBand = null;
        InitialSpectrumGenerator causticsBand = null;
        float waveVariance = 0f;
        for (int i = 0; i < BandCount; i++)
        {
            InitialSpectrumGenerator band = bands != null && i < bands.Length ? bands[i] : null;
            RenderTexture displacement = band != null ? band.DisplacementAndFoam : null;
            RenderTexture slope = band != null ? band.SlopeAndJacobian : null;
            // 仅当波段组件启用、周期长度有效且两张输出贴图都已创建时，才参与海洋合成
            bool ready = band != null && band.isActiveAndEnabled && band.GeneratedLengthScale > 0f &&
                         displacement != null && displacement.IsCreated() && slope != null && slope.IsCreated();
            // 未就绪的槽位回退绑定纯黑贴图，防止采样到已销毁纹理或未定义数据
            changed |= BindTexture(DisplacementIds[i], ready ? displacement : Texture2D.blackTexture,
                ref boundDisplacements[i]);
            changed |= BindTexture(SlopeIds[i], ready ? slope : Texture2D.blackTexture, ref boundSlopes[i]);
            if (!ready)
                continue;

            // 将世界坐标（米）映射到 [0, 1] 贴图平铺坐标的缩放系数
            tiling[i] = 1f / band.GeneratedLengthScale;
            // IFFT 的原点位于纹素 (0,0) 中心，需加半个纹素偏移对齐采样位置
            texelOffset[i] = 0.5f / displacement.width;
            weights[i] = Mathf.Max(0f, bandWeights[i]);
            firstReadyBand ??= band;
            causticsBand = band;
            if (weights[i] > 0f)
                waveVariance += EvaluateWaveVariance(band, weights[i]);
        }

        InitialSpectrumGenerator mainBand = bands != null && bands.Length > 0 ? bands[0] : null;
        Shader.SetGlobalFloat(SimulationTimeId, (float)(firstReadyBand?.SimulationTime ?? 0d));
        Shader.SetGlobalVector(WindDirectionId, GetWindDirection(mainBand));
        Shader.SetGlobalTexture(MainDisplacementId, boundDisplacements[0]);
        Shader.SetGlobalVector(MainWaveParamsId, tiling.x > 0f
            ? new Vector4(tiling.x, texelOffset.x, weights.x, 1f)
            : Vector4.zero);
        // 有义波幅 a_s = Hs / 2 = 2 * sqrt(m0)，直接用于波谷 AO 与浪尖薄度归一化
        float waveHeight = float.IsFinite(waveVariance) && waveVariance > 0f ? 2f * Mathf.Sqrt(waveVariance) : 0f;
        Shader.SetGlobalFloat(WaveHeightScaleId, Mathf.Max(MinimumWaveHeightScale, waveHeight));
        UpdateCaustics(causticsBand);
        sharedGlobalsOwner = this;

        changed |= BindVector(TilingId, tiling, ref appliedTiling);
        changed |= BindVector(TexelOffsetId, texelOffset, ref appliedTexelOffset);
        return BindVector(WeightId, weights, ref appliedWeights) || changed;
    }

    private void UpdateCaustics(InitialSpectrumGenerator sourceBand)
    {
        if (!enablePhysicalCaustics || causticsCompute == null || sourceBand == null
            || !SystemInfo.supportsComputeShaders ||
            !SystemInfo.IsFormatSupported(CausticsFormat, FormatUsage.LoadStore))
        {
            ClearCausticsGlobals();
            ReleaseCaustics();
            return;
        }

        if (!HasPhysicalCaustics)
        {
            ReleaseCaustics();
            var descriptor = new RenderTextureDescriptor(CausticsSize, CausticsSize, CausticsFormat, 0)
            {
                enableRandomWrite = true,
                useMipMap = true,
                autoGenerateMips = false
            };
            causticsTexture = new RenderTexture(descriptor)
            {
                name = "Ocean Caustics",
                filterMode = FilterMode.Trilinear,
                wrapMode = TextureWrapMode.Repeat,
                anisoLevel = 8,
                hideFlags = HideFlags.HideAndDontSave
            };
            if (!causticsTexture.Create())
            {
                ClearCausticsGlobals();
                ReleaseCaustics();
                return;
            }

            causticsAccumBuffer = new ComputeBuffer(CausticsSize * CausticsSize, sizeof(uint));
        }

        bool shaderChanged = cachedCausticsCompute != causticsCompute;
        if (shaderChanged)
        {
            clearCausticsKernel = causticsCompute.FindKernel("CS_ClearCaustics");
            splatCausticsKernel = causticsCompute.FindKernel("CS_SplatCaustics");
            resolveCausticsKernel = causticsCompute.FindKernel("CS_ResolveCaustics");
        }

        RenderTexture slope = sourceBand.SlopeAndJacobian;
        double time = sourceBand.SimulationTime;
        var settings = new Vector3(Mathf.Clamp(causticsFocusDepth, 0.5f, 6f),
            Mathf.Clamp(causticsSlopeScale, 0.25f, 3f), sourceBand.GeneratedLengthScale);
        if (shaderChanged || causticsSourceSlope != slope || !causticsSourceTime.Equals(time)
            || !causticsSourceSettings.Equals(settings))
        {
            causticsCompute.SetFloat(CausticsFocusDepthId, settings.x);
            causticsCompute.SetFloat(CausticsSlopeScaleId, settings.y);
            causticsCompute.SetFloat(CausticsPatchLengthId, settings.z);
            causticsCompute.SetTexture(splatCausticsKernel, CausticsSlopeId, slope);
            causticsCompute.SetBuffer(clearCausticsKernel, CausticsAccumId, causticsAccumBuffer);
            causticsCompute.SetBuffer(splatCausticsKernel, CausticsAccumId, causticsAccumBuffer);
            causticsCompute.SetBuffer(resolveCausticsKernel, CausticsAccumId, causticsAccumBuffer);
            causticsCompute.SetTexture(resolveCausticsKernel, CausticsOutputId, causticsTexture);
            causticsCompute.Dispatch(clearCausticsKernel, CausticsGroups, CausticsGroups, 1);
            causticsCompute.Dispatch(splatCausticsKernel, CausticsGroups, CausticsGroups, 1);
            causticsCompute.Dispatch(resolveCausticsKernel, CausticsGroups, CausticsGroups, 1);
            causticsTexture.GenerateMips();

            cachedCausticsCompute = causticsCompute;
            causticsSourceSlope = slope;
            causticsSourceTime = time;
            causticsSourceSettings = settings;
        }

        Shader.SetGlobalTexture(CausticsTextureId, causticsTexture);
        Shader.SetGlobalVector(CausticsParamsId, new Vector4(1f, 1f / settings.z, settings.x, CausticsSize));
    }

    private static void ClearCausticsGlobals()
    {
        Shader.SetGlobalTexture(CausticsTextureId, Texture2D.whiteTexture);
        Shader.SetGlobalVector(CausticsParamsId, Vector4.zero);
    }

    private void ReleaseCaustics()
    {
        causticsAccumBuffer?.Release();
        causticsAccumBuffer = null;
        cachedCausticsCompute = null;
        causticsSourceSlope = null;
        if (causticsTexture == null)
            return;

        causticsTexture.Release();
        if (Application.IsPlaying(gameObject))
            Destroy(causticsTexture);
        else
            DestroyImmediate(causticsTexture);
        causticsTexture = null;
    }

    private static Vector4 GetWindDirection(InitialSpectrumGenerator mainBand)
    {
        if (mainBand == null)
            return new Vector4(1f, 0f, 0f, 0f);

        var wind = mainBand.primaryWind;
        float degrees = mainBand.useWindSpectrum ? wind.directionDegrees : mainBand.directionDegrees;
        float radians = float.IsFinite(degrees) ? degrees * Mathf.Deg2Rad : 0f;
        float speed = float.IsFinite(wind.windSpeed) ? wind.windSpeed : 0f;
        return new Vector4(Mathf.Cos(radians), Mathf.Sin(radians), speed, 0f);
    }

    private static float EvaluateWaveVariance(InitialSpectrumGenerator band, float weight)
    {
        // 各波段按自身截断区间 [lowCutoff, highCutoff] 数值积分 m0，避免四波段重复叠加全谱高度；
        // 独立波段方差按 w²·m0 叠加，最终以有义波幅 2·sqrt(Σw²·m0) 反映真实波高量级。
        return band.EstimateCurrentBandVariance() * (weight * weight);
    }

    /// <summary>
    /// 若贴图引用发生变化（或尚未初始化），则将其写入属性块并更新缓存，返回是否发生了更新。
    /// </summary>
    private bool BindTexture(int id, Texture texture, ref Texture boundTexture)
    {
        if (propertiesApplied && texture == boundTexture)
            return false;

        properties.SetTexture(id, texture);
        boundTexture = texture;
        return true;
    }

    /// <summary>
    /// 若四维向量值发生变化（或尚未初始化），则将其写入属性块并更新缓存，返回是否发生了更新。
    /// </summary>
    private bool BindVector(int id, Vector4 value, ref Vector4 boundValue)
    {
        if (propertiesApplied && value.Equals(boundValue))
            return false;

        properties.SetVector(id, value);
        boundValue = value;
        return true;
    }

    /// <summary>
    /// 程序化构建“中心扇形 + 指数扩张同心环”的径向海面 Mesh。
    /// 顶点布局：索引 0 为圆心，随后逐环排列 ringCount × sectorCount 个顶点。
    /// </summary>
    /// <param name="ringCount">同心圆环总数。</param>
    /// <param name="sectorCount">每环圆周分段数。</param>
    /// <param name="outerRadius">最外环半径（米）。</param>
    private static Mesh CreateGrid(int ringCount, int sectorCount, float outerRadius)
    {
        // positions：顶点局部坐标（Y 恒为 0）；sampling：UV.x 存当前顶点附近的最大网格间距（米）
        var positions = new Vector3[1 + ringCount * sectorCount];
        var sampling = new Vector2[positions.Length];
        // 三角形索引总数：第 0 环为 sectorCount 个扇形三角形，其余每环每个扇区由 2 个三角形拼成四边形
        var indices = new int[sectorCount * (1 + (ringCount - 1) * 2) * 3];
        // 预先计算每个方位角的单位方向向量 (cosθ, sinθ)，避免内层循环重复调用三角函数
        var directions = new Vector2[sectorCount];
        float arc = 2f * Mathf.PI / sectorCount;
        for (int sector = 0; sector < sectorCount; sector++)
        {
            float angle = sector * arc;
            directions[sector] = new Vector2(Mathf.Cos(angle), Mathf.Sin(angle));
        }

        // 归一化指数系数，保证最外环（ring = ringCount - 1）半径恰好等于 outerRadius
        float radialScale = outerRadius / (Mathf.Exp(GridFalloff) - 1f);
        float previousRadius = 0f;
        int triangle = 0;
        for (int ring = 0; ring < ringCount; ring++)
        {
            // 当前环半径 r 随环号指数增长，使近处高密度、远处低密度
            float r = radialScale * (Mathf.Exp(GridFalloff * (ring + 1f) / ringCount) - 1f);
            // 取径向间距 (r - previousRadius) 与切向弧长 (r * arc) 的较大值，供顶点着色器选择位移 Mip 等级防止远处波浪闪烁
            float spacing = Mathf.Max(r - previousRadius, r * arc);
            int start = 1 + ring * sectorCount;
            for (int sector = 0; sector < sectorCount; sector++)
            {
                int current = start + sector;
                int next = start + (sector + 1) % sectorCount;
                Vector2 position = directions[sector] * r;
                positions[current] = new Vector3(position.x, 0f, position.y);
                sampling[current] = new Vector2(spacing, 0f);

                // 第 0 环内侧汇聚于圆心索引 0；外侧各环连接上一环对应顶点构成朝上（顺时针绕序）的三角形面
                int inner = ring == 0 ? 0 : current - sectorCount;
                indices[triangle++] = inner;
                indices[triangle++] = next;
                indices[triangle++] = current;
                if (ring > 0)
                {
                    indices[triangle++] = inner;
                    indices[triangle++] = next - sectorCount;
                    indices[triangle++] = next;
                }
            }

            previousRadius = r;
        }

        // 圆心顶点的采样间距复用第 1 环的最小间距
        sampling[0] = sampling[1];

        return new Mesh
        {
            name = "FFT Ocean Radial Grid",
            hideFlags = HideFlags.HideAndDontSave,
            // 顶点数超过 65535 时自动切换为 32 位索引缓冲
            indexFormat = positions.Length > ushort.MaxValue ? IndexFormat.UInt32 : IndexFormat.UInt16,
            vertices = positions,
            uv = sampling,
            triangles = indices,
            bounds = new Bounds(Vector3.zero, new Vector3(outerRadius * 2f, VerticalBounds, outerRadius * 2f))
        };
    }

    /// <summary>
    /// 组件禁用时释放程序化网格、清空纹理缓存引用并还原渲染器状态，防止悬挂引用或显存泄漏。
    /// </summary>
    private void OnDisable()
    {
        activeSurfaces.Remove(this);
        RenderPipelineManager.beginCameraRendering -= OnBeginCameraRendering;
        if (sharedGlobalsOwner == this)
        {
            Shader.SetGlobalFloat(SimulationTimeId, 0f);
            Shader.SetGlobalVector(WindDirectionId, GetWindDirection(null));
            Shader.SetGlobalTexture(MainDisplacementId, Texture2D.blackTexture);
            Shader.SetGlobalVector(MainWaveParamsId, Vector4.zero);
            Shader.SetGlobalFloat(WaveHeightScaleId, MinimumWaveHeightScale);
            ClearCausticsGlobals();
            sharedGlobalsOwner = null;
        }

        ReleaseCaustics();
        ReleaseMesh();
        System.Array.Clear(boundDisplacements, 0, boundDisplacements.Length);
        System.Array.Clear(boundSlopes, 0, boundSlopes.Length);
        properties?.Clear();
        if (meshRenderer != null)
        {
            meshRenderer.SetPropertyBlock(null);
            meshRenderer.ResetBounds();
        }
    }

    /// <summary>
    /// 解绑并安全销毁程序化生成的海面网格（兼容运行模式与编辑模式）。
    /// </summary>
    private void ReleaseMesh()
    {
        if (oceanMesh == null)
            return;
        if (meshFilter.sharedMesh == oceanMesh)
            meshFilter.sharedMesh = null;
        if (Application.IsPlaying(gameObject))
            Destroy(oceanMesh);
        else
            DestroyImmediate(oceanMesh);
        oceanMesh = null;
    }
}
