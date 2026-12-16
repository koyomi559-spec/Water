using System;
using UnityEngine;
using static SpectrumScratchSet;

/// <summary>
/// 单层 FFT 海洋频谱生成器与逐帧 GPU 模拟调度器。
/// <para>
/// 作用：
/// 1. 在初始化阶段（Generate）根据 JONSWAP 海洋波谱与方向扩散模型，调用 Compute Shader
///    生成静态初始频谱 H0(k) 及其共轭打包纹理，并预计算静态有限水深色散频率表 ω(k)。
/// 2. 在运行模式每帧（Update -> AdvanceSpectrum）按当前时间推进频谱相位、打包位移与偏导场，
///    执行两次二维 Stockham IFFT，并组装最终可供渲染采样的位移/泡沫图与坡度/Jacobian/泡沫图。
/// 3. 在多波段场景（FFTOcean.unity）中，同一个物体会挂载 4 个本组件实例分别模拟不同尺度的波浪，
///    它们通过 SpectrumScratchSet 共享同一套瞬态计算纹理；同时保留单层预览材质（FFTOceanPreview）绑定能力。
/// </para>
/// </summary>
[ExecuteAlways]
public class InitialSpectrumGenerator : MonoBehaviour
{
    /// <summary>
    /// 基于物理风场参数（风速、风区长度、风向等）配置的单组方向风浪频谱。
    /// </summary>
    [System.Serializable]
    public struct WindSpectrum
    {
        /// <summary>该风浪频谱的整体能量振幅缩放系数（设为 0 表示禁用该风谱）。</summary>
        [Min(0f)] public float scale;

        /// <summary>海面 10 米高处的风速（m/s），决定波高与主波周期。</summary>
        [Min(1f)] public float windSpeed;

        /// <summary>风区长度 / 吹程（米），即风持续吹过海面的距离，越长则涌浪越充分发展。</summary>
        [Min(1f)] public float fetch;

        /// <summary>主风向角度（度，范围 -180° ~ 180°），决定波浪主要传播方向。</summary>
        [Range(-180f, 180f)] public float directionDegrees;

        /// <summary>方向扩散混合权重（0 = 简单余弦平方分布，1 = 完整 Hasselmann/JONSWAP 方向扩散）。</summary>
        [Range(0f, 1f)] public float spreadBlend;

        /// <summary>涌浪集中度（0 ~ 1），越大则波浪方向越集中、波列越整齐。</summary>
        [Range(0f, 1f)] public float swell;

        /// <summary>JONSWAP 谱峰增强因子 γ（典型海洋值为 3.3），越大谱峰越尖锐。</summary>
        [Range(1f, 10f)] public float gamma;

        /// <summary>高频短波衰减系数，用于抑制过小波长的毛刺与噪点。</summary>
        [Range(0f, 100f)] public float shortWavesFade;

        /// <summary>
        /// 校验风谱内所有浮点参数均为有限值（非 NaN 且非无穷大），防止 GPU 写出污染数据。
        /// </summary>
        internal bool HasFiniteParameters() =>
            float.IsFinite(scale) && float.IsFinite(windSpeed) && float.IsFinite(fetch) &&
            float.IsFinite(directionDegrees) && float.IsFinite(spreadBlend) && float.IsFinite(swell) &&
            float.IsFinite(gamma) && float.IsFinite(shortWavesFade);

        /// <summary>
        /// 按 JONSWAP 经验公式，由风速、风区长度和重力加速度推导出 GPU 所需的形状参数向量。
        /// 返回 Vector4 = (scale, alpha, peakOmega, gamma)。
        /// </summary>
        public Vector4 Shape(float gravity)
        {
            // 钳制风速与吹程，防止经验幂次公式溢出
            float speed = Mathf.Clamp(windSpeed, 1f, 100f);
            float distance = Mathf.Clamp(fetch, 1f, 10000000f);
            // Phillips 常数 α：随无量纲吹程 (g * F / U^2) 衰减
            float alpha = 0.076f * Mathf.Pow(gravity * distance / (speed * speed), -0.22f);
            // 谱峰角频率 ω_p（rad/s）：风速越大或吹程越长，主波周期越长、ω_p 越小
            float peakOmega = 22f * Mathf.Pow(gravity * gravity / (speed * distance), 1f / 3f);
            return new Vector4(Mathf.Clamp(scale, 0f, 10000f), Mathf.Clamp(alpha, 0.0001f, 0.1f),
                Mathf.Clamp(peakOmega, 0.1f, 5f), Mathf.Clamp(gamma, 1f, 10f));
        }

        /// <summary>
        /// 打包方向扩散参数供 Compute Shader 使用：
        /// Vector4 = (主风向弧度, 方向扩散混合, 涌浪度, 短波衰减)。
        /// </summary>
        public Vector4 Spreading => new Vector4(directionDegrees * Mathf.Deg2Rad,
            Mathf.Clamp01(spreadBlend), Mathf.Clamp01(swell), Mathf.Clamp(shortWavesFade, 0f, 100f));
    }

    /// <summary>核心海洋模拟 Compute Shader（指向 Assets/Shader/InitialSpectrum.compute）。</summary>
    public ComputeShader spectrumShader;

    // ==================== 频率网格与物理环境参数 ====================
    /// <summary>二维 FFT 网格边长分辨率（自动对齐到 8 ~ 1024 间最近的 2 的幂，默认 256）。</summary>
    [Header("Frequency grid")] [Range(8, 1024)]
    public int resolution = 256;

    /// <summary>当前波段在世界空间中平铺一次的周期边长（米），越大波长范围越长。</summary>
    [Tooltip("Periodic patch length in metres.")] [Min(1f)]
    public float lengthScale = 256f;

    /// <summary>高斯随机初始相位种子（不同波段应设置不同种子以防波峰同步重合）。</summary>
    public int seed = 12345;

    /// <summary>重力加速度 g（m/s²，地球海面标准值为 9.81）。</summary>
    [Min(0.001f)] public float gravity = 9.81f;

    /// <summary>海水深度 h（米），参与有限水深色散关系 ω² = g·k·tanh(k·h) 与 TMA 浅水修正。</summary>
    [Min(0.01f)] public float depth = 100f;

    // ==================== 手动 JONSWAP 参数（useWindSpectrum == false 时生效） ====================
    /// <summary>手动模式下频谱振幅缩放系数。</summary>
    [Header("JONSWAP")] [Min(0f)] public float scale = 1f;

    /// <summary>手动模式下 Phillips 能量常数 α。</summary>
    [Range(0.0001f, 0.1f)] public float alpha = 0.0081f;

    /// <summary>手动模式下谱峰角频率 ω_p（rad/s）。</summary>
    [Tooltip("Spectral peak angular frequency in radians per second.")] [Range(0.1f, 5f)]
    public float peakOmega = 1.2f;

    /// <summary>手动模式下 JONSWAP 谱峰增强因子 γ。</summary>
    [Range(1f, 10f)] public float gamma = 3.3f;

    // ==================== 方向扩散与频带截断参数 ====================
    /// <summary>手动模式下的主风向（度）。</summary>
    [Header("Tutorial corrections")] [Range(-180f, 180f)]
    public float directionDegrees = 45f;

    /// <summary>手动模式下的方向扩散混合权重。</summary>
    [Range(0f, 1f)] public float spreadBlend = 1f;

    /// <summary>手动模式下的涌浪集中度。</summary>
    [Range(0f, 1f)] public float swell = 0.3f;

    /// <summary>手动模式下的短波衰减系数。</summary>
    [Range(0f, 100f)] public float shortWavesFade = 1f;

    /// <summary>波数下限截止 |k|_min（rad/m）：滤除比当前波段更长的波，避免与大尺度波段能量重复。</summary>
    [Min(0f)] public float lowCutoff = 0.0001f;

    /// <summary>波数上限截止 |k|_max（rad/m）：滤除比当前波段更短的波，避免高频混叠与重复。</summary>
    [Min(0f)] public float highCutoff = 100f;

    // ==================== 双风谱与多尺度级联设置 ====================
    /// <summary>是否使用 primaryWind 的风速/吹程推导主 JONSWAP 参数；false 时改用上方手动参数。</summary>
    [Header("Wind spectra and bandwidth")]
    [Tooltip("Derive the primary JONSWAP parameters from wind speed (m/s) and fetch (m).")]
    public bool useWindSpectrum;

    /// <summary>主方向风浪频谱（如主导风向的大浪）。</summary>
    public WindSpectrum primaryWind;

    /// <summary>次方向风浪频谱（交叉涌浪；scale 为 0 时自动禁用）。</summary>
    [Tooltip("A second directional spectrum. Scale zero disables it.")]
    public WindSpectrum secondaryWind;

    /// <summary>波数截止边界处的平滑过渡比例（0 ~ 0.4），让相邻尺度波段在交界处平滑衔接不出现硬断层。</summary>
    [Tooltip("Fractional overlap at the low and high cutoffs. Adjacent bands use the same value.")] [Range(0f, 0.4f)]
    public float bandBlend;

    /// <summary>是否为渲染输出贴图启用三线性过滤与 Mipmap（大尺度径向海面网格必须开启以防远处闪烁）。</summary>
    [Tooltip("Generate filtered levels on the renderable maps for a large ocean mesh.")]
    public bool filterOceanMaps;

    // ==================== 尖峰度与 Jacobian 白沫参数 ====================
    /// <summary>X/Z 轴水平偏移（Choppiness）缩放系数；越大波峰越尖锐，过大易发生自交折叠。</summary>
    [Header("Jacobian foam")] [Tooltip("Horizontal displacement multipliers for the X and Z axes.")]
    public Vector2 waveSharpness = Vector2.one;

    /// <summary>泡沫生成阈值偏置：当 shapedJacobian 小于 foamBias 时判定波面发生压缩并生成泡沫。</summary>
    [Range(0f, 1f)] public float foamBias = 0.65f;

    /// <summary>对压缩 Jacobian 进行非线性的幂次整形指数，控制泡沫边缘对比度。</summary>
    [Range(0.01f, 4f)] public float foamPower = 2f;

    /// <summary>每 1/60 秒按压缩量累加到历史泡沫上的增量速率。</summary>
    [Tooltip("Foam added per 1/60 second, scaled by compression.")] [Range(0f, 1f)]
    public float foamAdd = 0.2f;

    /// <summary>每 1/60 秒的指数泡沫衰减速率，决定白沫残留拖尾的持续时间。</summary>
    [Tooltip("Exponential foam decay per 1/60 second.")] [Range(0f, 1f)]
    public float foamDecayRate = 0.05f;

    [Tooltip("Surface foam advection speed as a fraction of wind speed (0 disables advection).")] [Range(0f, 0.35f)]
    public float foamAdvectionFactor = 0.08f;

    // ==================== 每波段持久化的 GPU 渲染纹理（共 6 张，含内部 dispersionMap） ====================
    /// <summary>持久化打包初始频谱（ARGBFloat）：RG = H0(k)，BA = conj(H0(-k))。</summary>
    [Header("Spectrum and ocean maps")]
    [SerializeField, Tooltip("RG = H0(k), BA = the conjugate of H0(-k).")] private RenderTexture packedSpectrum;

    /// <summary>持久化渲染输出-位移与泡沫图（优先 ARGBHalf）：RGBA = (水平X位移, 高度Y, 水平Z位移, 泡沫)。</summary>
    [SerializeField, Tooltip("RGBA = displaced X, height, displaced Z, foam.")] private RenderTexture displacementAndFoam;

    /// <summary>持久化渲染输出-坡度与泡沫图（优先 ARGBHalf）：RG = 修正坡度(X,Z)，B = 坡度二阶矩(sx^2 + sz^2)，A = 泡沫。</summary>
    [SerializeField, Tooltip("RG = corrected X/Z slopes, B = slope second moment (sx^2 + sz^2), A = foam.")] private RenderTexture slopeAndJacobian;

    /// <summary>当前帧泡沫历史缓冲（RFloat）：R = 累积泡沫强度（0 ~ 1），用全精度避免高帧率增量下溢。</summary>
    [SerializeField, Tooltip("R = accumulated foam, from zero to one.")] private RenderTexture foamMask;
    private RenderTexture foamHistoryPrevious;

    /// <summary>只读访问：共轭打包后的静态初始频谱。</summary>
    public RenderTexture PackedSpectrum => packedSpectrum;

    /// <summary>只读访问：当前帧空间位移与泡沫图。</summary>
    public RenderTexture DisplacementAndFoam => displacementAndFoam;

    /// <summary>只读访问：当前帧表面坡度、坡度二阶矩与泡沫图。</summary>
    public RenderTexture SlopeAndJacobian => slopeAndJacobian;

    /// <summary>只读访问：时域累积泡沫历史图。</summary>
    public RenderTexture FoamMask => foamMask;

    /// <summary>只读访问：最近一次成功生成频谱所使用的世界空间周期长度（米）。</summary>
    public float GeneratedLengthScale => generatedLengthScale;

    /// <summary>只读访问：按当前波段截断区间数值积分得到的理论海面方差 m0（m²）。</summary>
    public float EstimatedVariance => estimatedVariance;

    public double SimulationTime => simulationTime;
    public bool HasSpectrum => hasSpectrum;
    public bool PauseAutomaticSimulation { get; set; }

    private double simulationTime;

    /// <summary>持久化静态色散频率查找表（RFloat）：R = ω(k)，初始化时算一次，逐帧直接查表省去超越函数。</summary>
    private RenderTexture dispersionMap;

    /// <summary>从 SpectrumScratchSet 借用的按分辨率共享的 5 张瞬态计算纹理集合。</summary>
    private SpectrumScratchSet scratch;

    /// <summary>缓存同物体上的 MeshRenderer，用于单层预览材质（FFTOceanPreview）绑定。</summary>
    private MeshRenderer meshRenderer;

    /// <summary>单层预览专用的 MaterialPropertyBlock，避免修改共享预览材质。</summary>
    private MaterialPropertyBlock oceanProperties;

    /// <summary>当前已缓存好 Kernel 索引的 ComputeShader 引用（用于检测 Inspector 切换 Shader 资产）。</summary>
    private ComputeShader cachedShader;

    /// <summary>预缓存的 6 个 Compute Shader Kernel 句柄与线程组尺寸。</summary>
    private Kernel initialize, packConjugate, updateAndPack, horizontalIfft, verticalIfft, assemble;

    /// <summary>needsRegeneration：参数或启用状态变化需重建初始频谱；hasSpectrum：是否已具备有效频谱可逐帧演化。</summary>
    private bool needsRegeneration, hasSpectrum;

    /// <summary>记录当前已生成频谱实际使用的 lengthScale（避免编辑期修改字段后未重建前产生不一致）。</summary>
    private float generatedLengthScale;

    /// <summary>记录最近一次生成频谱对应的波段理论方差 m0（m²）。</summary>
    private float estimatedVariance;

    /// <summary>
    /// 组件启用时缓存 MeshRenderer，并标记需要在下一帧重新生成初始频谱与纹理。
    /// </summary>
    private void OnEnable()
    {
        TryGetComponent(out meshRenderer);
        simulationTime = 0d;
        needsRegeneration = true;
    }

    /// <summary>
    /// Inspector 中任意参数被修改时触发，标记下一帧自动重建初始频谱。
    /// </summary>
    private void OnValidate() => needsRegeneration = true;

    /// <summary>
    /// 每帧调度入口：
    /// 1. 若需要重建、Shader 资产被替换或发生 RT 丢失，则重新执行完整初始化 Generate()。
    /// 2. 否则在运行模式下，按当前时间与帧步长推进频谱演化、执行 IFFT 并更新输出贴图。
    /// </summary>
    private void Update()
    {
        if (PauseAutomaticSimulation || spectrumShader == null)
            return;

        if (needsRegeneration || (hasSpectrum && (cachedShader != spectrumShader || !TexturesReady())))
        {
            Generate();
        }
        else if (hasSpectrum && Application.IsPlaying(gameObject))
        {
            float deltaTime = Time.deltaTime;
            simulationTime += deltaTime;
            float foamStep = Mathf.Clamp(deltaTime * 60f, 0f, 4f);
            AdvanceSpectrum((float)simulationTime, foamStep, resetFoam: false);
        }
    }

    /// <summary>
    /// 执行完整初始化流程：校验并钳制参数 -> 缓存 Kernel -> 分配/借用纹理 -> 生成静态初始频谱与色散表 -> 计算首帧输出。
    /// 可通过 Inspector 右键菜单“Regenerate Initial Spectrum”手动触发。
    /// </summary>
    [ContextMenu("Regenerate Initial Spectrum")]
    public void Generate()
    {
        simulationTime = 0d;
        if (!GenerateInitialSpectrum())
            return;

        float deltaTime = Application.IsPlaying(gameObject) ? Time.deltaTime : 1f / 60f;
        float foamStep = Mathf.Clamp(deltaTime * 60f, 0f, 4f);
        AdvanceSpectrum((float)simulationTime, foamStep, resetFoam: true);
        hasSpectrum = true;
        BindOceanMaps(displacementAndFoam, slopeAndJacobian, ready: true);
    }

    /// <summary>重置泡沫历史，按固定步长推进到指定时刻。</summary>
    public void SimulateDeterministic(double targetTimeSeconds, int foamWarmupSteps = 0,
        float fixedStepSeconds = 1f / 60f)
    {
        if (!double.IsFinite(targetTimeSeconds) || targetTimeSeconds < 0d || targetTimeSeconds > float.MaxValue)
            throw new ArgumentOutOfRangeException(nameof(targetTimeSeconds));
        if (!float.IsFinite(fixedStepSeconds) || fixedStepSeconds <= 0f)
            throw new ArgumentOutOfRangeException(nameof(fixedStepSeconds));

        int warmupSteps = Math.Max(0, foamWarmupSteps);
        double startTime = targetTimeSeconds - warmupSteps * (double)fixedStepSeconds;
        if (startTime < -float.MaxValue)
            throw new ArgumentOutOfRangeException(nameof(fixedStepSeconds), "The warmup start exceeds the shader time range.");

        if ((!hasSpectrum || needsRegeneration || cachedShader != spectrumShader || !TexturesReady()) &&
            !GenerateInitialSpectrum())
            return;

        float foamStep = Mathf.Clamp(fixedStepSeconds * 60f, 0f, 4f);
        AdvanceSpectrum((float)startTime, foamStep, resetFoam: true);
        // 从目标时刻反推每一步，末步精确使用目标时刻。
        for (int remaining = warmupSteps - 1; remaining >= 0; remaining--)
        {
            double time = targetTimeSeconds - remaining * (double)fixedStepSeconds;
            AdvanceSpectrum((float)time, foamStep, resetFoam: false);
        }

        simulationTime = targetTimeSeconds;
        hasSpectrum = true;
        BindOceanMaps(displacementAndFoam, slopeAndJacobian, ready: true);
    }

    /// <summary>初始化静态频谱与色散表，首帧由调用方按自己的时钟推进。</summary>
    private bool GenerateInitialSpectrum()
    {
        needsRegeneration = false;
        hasSpectrum = false;
        if (spectrumShader == null)
        {
            ReleaseResources();
            Debug.LogError("Assign InitialSpectrum.compute before generating the spectrum.", this);
            return false;
        }

        if (!ValidateAndClampParameters() || !CacheKernels())
        {
            ReleaseResources();
            return false;
        }
        if (!EnsureTextures())
            return false;

        generatedLengthScale = lengthScale;
        DispatchInitialSpectrum();
        return true;
    }

    /// <summary>
    /// 检查硬件 Compute/随机写支持、用零 GC 栈数组校验全部参数无 NaN/Infinity，并把参数钳制到安全范围。
    /// </summary>
    private bool ValidateAndClampParameters()
    {
        if (!SystemInfo.supportsComputeShaders || !SupportsRandomWrite(RenderTextureFormat.ARGBFloat) ||
            !SupportsRandomWrite(RenderTextureFormat.RFloat))
        {
            Debug.LogError("This device requires Compute Shader and ARGBFloat/RFloat random-write support.", this);
            return false;
        }

        // 使用 stackalloc 在栈上收集标量参数，避免每次重建产生堆内存与 GC 分配
        ReadOnlySpan<float> parameters = stackalloc float[]
        {
            lengthScale, gravity, depth, scale, alpha, peakOmega, gamma, directionDegrees, spreadBlend,
            swell, shortWavesFade, lowCutoff, highCutoff, bandBlend,
            waveSharpness.x, waveSharpness.y, foamBias, foamPower, foamAdd, foamDecayRate, foamAdvectionFactor
        };

        if (!AllFinite(parameters) || !primaryWind.HasFiniteParameters() || !secondaryWind.HasFiniteParameters())
        {
            Debug.LogError("Spectrum parameters must be finite numbers.", this);
            return false;
        }

        // 对齐分辨率到 2 的幂（Stockham IFFT 硬性前提），并钳制物理与频谱参数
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
        foamAdvectionFactor = Mathf.Clamp(foamAdvectionFactor, 0f, 0.35f);
        return true;
    }

    /// <summary>检查只读跨度内所有浮点数是否均为有限值。</summary>
    private static bool AllFinite(ReadOnlySpan<float> values)
    {
        foreach (float value in values)
            if (!float.IsFinite(value))
                return false;

        return true;
    }

    /// <summary>
    /// 每次生成频谱时刷新 Kernel 缓存，脚本热重载后 Shader 引用可能保留而 Kernel 数据会丢失。
    /// </summary>
    private bool CacheKernels()
    {
        if (!TryCacheKernel("CS_InitializeSpectrum", out initialize) ||
            !TryCacheKernel("CS_PackSpectrumConjugate", out packConjugate) ||
            !TryCacheKernel("CS_UpdateAndPackSpectrum", out updateAndPack) ||
            !TryCacheKernel("CS_HorizontalIFFT", out horizontalIfft) ||
            !TryCacheKernel("CS_VerticalIFFT", out verticalIfft) ||
            !TryCacheKernel("CS_AssembleOceanMaps", out assemble))
            return false;

        cachedShader = spectrumShader;
        return true;
    }

    private bool TryCacheKernel(string kernelName, out Kernel kernel)
    {
        kernel = default;
        if (!spectrumShader.HasKernel(kernelName))
        {
            Debug.LogError($"The spectrum shader must contain {kernelName}.", this);
            return false;
        }

        int index = spectrumShader.FindKernel(kernelName);
        if (index < 0)
        {
            Debug.LogError($"Could not find spectrum kernel {kernelName}.", this);
            return false;
        }

        spectrumShader.GetKernelThreadGroupSizes(index, out uint x, out uint y, out uint z);
        if (x == 0 || y == 0 || z == 0)
        {
            Debug.LogError($"Spectrum kernel {kernelName} has an invalid thread group size ({x}, {y}, {z}).", this);
            return false;
        }

        kernel = new Kernel(index, (int)x, (int)y);
        return true;
    }

    /// <summary>
    /// 调度初始化阶段的两个 Kernel：
    /// 1. CS_InitializeSpectrum：计算初始高斯频谱 H0(k)（临时借用 IfftIntermediate 存放）和静态色散表 ω(k)。
    /// 2. CS_PackSpectrumConjugate：把 H0(k) 与 conj(H0(-k)) 打包进持久化纹理 packedSpectrum。
    /// 注意：多个波段共用同一个 ComputeShader 资产，因此每次提交前都要重新写入本波段的参数。
    /// </summary>
    private void DispatchInitialSpectrum()
    {
        var shader = cachedShader;
        SetGridParameters();
        shader.SetFloat(ShaderIds.Gravity, gravity);
        shader.SetFloat(ShaderIds.Depth, depth);
        shader.SetInt(ShaderIds.Seed, seed);
        Vector4 primaryShape = useWindSpectrum
            ? primaryWind.Shape(gravity)
            : new Vector4(scale, alpha, peakOmega, gamma);
        Vector4 primarySpreading = useWindSpectrum
            ? primaryWind.Spreading
            : new Vector4(directionDegrees * Mathf.Deg2Rad, spreadBlend, swell, shortWavesFade);
        Vector4 secondaryShape = secondaryWind.Shape(gravity);
        Vector4 secondarySpreading = secondaryWind.Spreading;
        float clampedBandBlend = Mathf.Clamp(bandBlend, 0f, 0.4f);

        shader.SetVector(ShaderIds.PrimaryShape, primaryShape);
        shader.SetVector(ShaderIds.PrimarySpreading, primarySpreading);
        shader.SetVector(ShaderIds.SecondaryShape, secondaryShape);
        shader.SetVector(ShaderIds.SecondarySpreading, secondarySpreading);
        shader.SetFloat(ShaderIds.BandBlend, clampedBandBlend);
        shader.SetFloat(ShaderIds.LowCutoff, lowCutoff);
        shader.SetFloat(ShaderIds.HighCutoff, highCutoff);

        estimatedVariance = ComputeBandVariance(gravity, depth, GeneratedLengthScale, scratch.Size,
            lowCutoff, highCutoff, clampedBandBlend, primaryShape, primarySpreading.w,
            secondaryShape, secondarySpreading.w);

        // 直接借用共享池的 IfftIntermediate 作为临时初始频谱缓冲，省去常驻的 initialSpectrum 显存
        var initialBuffer = scratch[ScratchMap.IfftIntermediate];
        shader.SetTexture(initialize.Index, ShaderIds.InitialSpectrum, initialBuffer);
        shader.SetTexture(initialize.Index, ShaderIds.Dispersion, dispersionMap);
        initialize.DispatchGrid(shader, scratch.Size);

        shader.SetTexture(packConjugate.Index, ShaderIds.InitialSpectrumInput, initialBuffer);
        shader.SetTexture(packConjugate.Index, ShaderIds.PackedSpectrum, packedSpectrum);
        packConjugate.DispatchGrid(shader, scratch.Size);
    }

    /// <summary>
    /// 推进单帧模拟管线（共 6 次 Dispatch）：
    /// 1 次频域演化与打包 -> 2 次位移场横纵 IFFT -> 2 次偏导场横纵 IFFT -> 1 次空间贴图与泡沫组装。
    /// </summary>
    /// <param name="time">当前模拟时间（秒）。</param>
    /// <param name="step">以 60 FPS 为基准归一化的时间步长（deltaTime * 60）。</param>
    /// <param name="resetFoam">是否清空泡沫历史（初始化首帧为 true，后续帧为 false）。</param>
    private void AdvanceSpectrum(float time, float step, bool resetFoam)
    {
        DispatchSpectrum(time);
        TransformSpectrum(scratch[ScratchMap.PackedDisplacement], scratch[ScratchMap.SpatialDisplacement]);
        TransformSpectrum(scratch[ScratchMap.PackedDerivative], scratch[ScratchMap.SpatialDerivatives]);
        AssembleOceanMaps(step, resetFoam);
    }

    /// <summary>
    /// 调度合并后的频域更新与打包 Kernel（CS_UpdateAndPackSpectrum），
    /// 直接读取静态 packedSpectrum 与 dispersionMap，输出两张供 IFFT 变换的复数打包频谱。
    /// </summary>
    private void DispatchSpectrum(float time)
    {
        var shader = cachedShader;
        SetGridParameters();
        shader.SetFloat(ShaderIds.SpectrumTime, time);
        shader.SetTexture(updateAndPack.Index, ShaderIds.PackedSpectrumInput, packedSpectrum);
        shader.SetTexture(updateAndPack.Index, ShaderIds.DispersionInput, dispersionMap);
        shader.SetTexture(updateAndPack.Index, ShaderIds.PackedDisplacementSpectrum, scratch[ScratchMap.PackedDisplacement]);
        shader.SetTexture(updateAndPack.Index, ShaderIds.PackedDerivativeSpectrum,
            scratch[ScratchMap.PackedDerivative]);
        updateAndPack.DispatchGrid(shader, scratch.Size);
    }

    /// <summary>向共享的 ComputeShader 写入当前波段的网格尺寸与世界周期长度。</summary>
    private void SetGridParameters()
    {
        cachedShader.SetInt(ShaderIds.Resolution, scratch.Size);
        cachedShader.SetFloat(ShaderIds.LengthScale, GeneratedLengthScale);
    }

    /// <summary>
    /// 对一张打包频谱执行二维逆傅里叶变换（先逐行横向 IFFT，再逐列纵向 IFFT），
    /// 每个线程组负责变换一整行或一整列，因此线程组数等于分辨率 Size。
    /// </summary>
    private void TransformSpectrum(RenderTexture spectrum, RenderTexture spatialOutput)
    {
        if (!horizontalIfft.IsValid || !verticalIfft.IsValid)
            return;

        RenderTexture intermediate = scratch[ScratchMap.IfftIntermediate];
        var shader = cachedShader;
        shader.SetTexture(horizontalIfft.Index, ShaderIds.IfftInput, spectrum);
        shader.SetTexture(horizontalIfft.Index, ShaderIds.IfftOutput, intermediate);
        shader.Dispatch(horizontalIfft.Index, scratch.Size, 1, 1);

        shader.SetTexture(verticalIfft.Index, ShaderIds.IfftInput, intermediate);
        shader.SetTexture(verticalIfft.Index, ShaderIds.IfftOutput, spatialOutput);
        shader.Dispatch(verticalIfft.Index, scratch.Size, 1, 1);
    }

    /// <summary>
    /// 调度 CS_AssembleOceanMaps，把 IFFT 空间位移与偏导场组装为最终渲染贴图并更新 Jacobian 泡沫历史；
    /// 若启用了 Mipmap，则立即在 GPU 上生成两张输出贴图的多级渐远纹理。
    /// </summary>
    private void AssembleOceanMaps(float step, bool resetFoam)
    {
        // Swap the previous SRV and current UAV before a history step. Reset writes a fresh current map.
        if (!resetFoam)
            (foamHistoryPrevious, foamMask) = (foamMask, foamHistoryPrevious);

        float advectionFactor = Mathf.Clamp(foamAdvectionFactor, 0f, 0.35f);
        float windDegrees = useWindSpectrum ? primaryWind.directionDegrees : directionDegrees;
        float windRadians = windDegrees * Mathf.Deg2Rad;
        float windSpeed = useWindSpectrum ? Mathf.Clamp(primaryWind.windSpeed, 0f, 40f) : 6f;
        float deltaSeconds = step / 60f;
        float uvDistance = GeneratedLengthScale > 0f
            ? windSpeed * advectionFactor * deltaSeconds / GeneratedLengthScale
            : 0f;
        Vector4 advectionOffset = resetFoam
            ? Vector4.zero
            : new Vector4(Mathf.Cos(windRadians) * uvDistance, Mathf.Sin(windRadians) * uvDistance, 0f, 0f);

        var shader = cachedShader;
        shader.SetVector(ShaderIds.WaveSharpness, new Vector4(waveSharpness.x, waveSharpness.y, 0f, 0f));
        shader.SetFloat(ShaderIds.FoamBias, Mathf.Clamp01(foamBias));
        shader.SetFloat(ShaderIds.FoamPower, Mathf.Clamp(foamPower, 0.01f, 4f));
        shader.SetFloat(ShaderIds.FoamAdd, Mathf.Clamp01(foamAdd));
        shader.SetFloat(ShaderIds.FoamDecayRate, Mathf.Clamp01(foamDecayRate));
        shader.SetFloat(ShaderIds.FoamStep, step);
        shader.SetInt(ShaderIds.ResetFoam, resetFoam ? 1 : 0);
        shader.SetVector(ShaderIds.FoamAdvectionOffset, advectionOffset);
        shader.SetTexture(assemble.Index, ShaderIds.SpatialDisplacementInput, scratch[ScratchMap.SpatialDisplacement]);
        shader.SetTexture(assemble.Index, ShaderIds.SpatialDerivativesInput, scratch[ScratchMap.SpatialDerivatives]);
        shader.SetTexture(assemble.Index, ShaderIds.DisplacementAndFoam, displacementAndFoam);
        shader.SetTexture(assemble.Index, ShaderIds.SlopeAndJacobian, slopeAndJacobian);
        shader.SetTexture(assemble.Index, ShaderIds.FoamHistoryInput, foamHistoryPrevious);
        shader.SetTexture(assemble.Index, ShaderIds.FoamHistory, foamMask);
        assemble.DispatchGrid(shader, scratch.Size);

        if (!displacementAndFoam.useMipMap)
            return;

        // 手动触发 GPU 生成 Mipmap，供远景海面顶点 LOD 与片元三线性过滤采样使用
        displacementAndFoam.GenerateMips();
        slopeAndJacobian.GenerateMips();
    }

    /// <summary>
    /// 兼容单层预览材质（FFTOceanPreview.shader）：
    /// 仅当当前物体上的材质存在 _DisplacementAndFoam 属性时，才通过 MaterialPropertyBlock 注入单层贴图与网格参数。
    /// 四波段主场景使用 FFTOceanSurface 管理绑定，材质没有该属性，会直接返回。
    /// </summary>
    private void BindOceanMaps(Texture displacementMap, Texture slopeMap, bool ready)
    {
        if (meshRenderer == null && !TryGetComponent(out meshRenderer))
            return;

        Material material = meshRenderer.sharedMaterial;
        if (material == null || !material.HasProperty(ShaderIds.DisplacementAndFoam))
            return;

        oceanProperties ??= new MaterialPropertyBlock();
        meshRenderer.GetPropertyBlock(oceanProperties);
        oceanProperties.SetTexture(ShaderIds.DisplacementAndFoam, displacementMap);
        oceanProperties.SetTexture(ShaderIds.SlopeAndJacobian, slopeMap);
        // 世界原点对应纹素 (0, 0) 的中心，需要 0.5 / width 的半纹素 UV 补偿
        oceanProperties.SetVector(ShaderIds.OceanGrid, ready
            ? new Vector4(1f / GeneratedLengthScale, 0.5f / displacementMap.width, 1f, 0f)
            : Vector4.zero);
        meshRenderer.SetPropertyBlock(oceanProperties);
    }

    /// <summary>检查共享临时缓冲与本波段 6 张持久化纹理是否全部处于有效创建状态。</summary>
    private bool TexturesReady() => scratch != null && scratch.IsReady &&
                                    IsCreated(packedSpectrum) && IsCreated(dispersionMap) &&
                                    IsCreated(displacementAndFoam) && IsCreated(slopeAndJacobian) &&
                                    IsCreated(foamMask) && IsCreated(foamHistoryPrevious);

    /// <summary>
    /// 向共享池借用匹配当前分辨率的瞬态缓冲，并确保本波段 6 张持久化纹理全部创建成功。
    /// 任一环节失败时回滚释放全部资源并打印错误。
    /// </summary>
    private bool EnsureTextures()
    {
        if (scratch == null || scratch.Retired || scratch.Size != resolution)
        {
            Release(ref scratch);
            scratch = SpectrumScratchSet.Acquire(resolution);
        }

        if (scratch.EnsureCreated() &&
            EnsureTexture(ref packedSpectrum, resolution, "Packed Ocean Spectrum") &&
            EnsureTexture(ref dispersionMap, resolution, "Ocean Dispersion", RenderTextureFormat.RFloat) &&
            EnsureTexture(ref foamMask, resolution, "Jacobian Foam History", RenderTextureFormat.RFloat,
                FilterMode.Bilinear) &&
            EnsureTexture(ref foamHistoryPrevious, resolution, "Jacobian Foam History Previous",
                RenderTextureFormat.RFloat, FilterMode.Bilinear) &&
            EnsureOceanMaps())
            return true;

        ReleaseResources();
        Debug.LogError("Could not create the ocean simulation textures.", this);
        return false;
    }

    /// <summary>
    /// 创建两张最终渲染输出贴图：优先使用 16 位半浮点 ARGBHalf（显存与采样带宽减半），
    /// 若硬件不支持或创建失败则自动回退到全精度 ARGBFloat。
    /// </summary>
    private bool EnsureOceanMaps()
    {
        // 若此前已回退选择了 ARGBFloat，尽量沿用该格式避免反复尝试失败的 Half 格式
        RenderTextureFormat format = displacementAndFoam != null ? displacementAndFoam.format
            : SupportsRandomWrite(RenderTextureFormat.ARGBHalf) ? RenderTextureFormat.ARGBHalf
            : RenderTextureFormat.ARGBFloat;
        return TryCreateOceanMaps(format) ||
               (format == RenderTextureFormat.ARGBHalf && TryCreateOceanMaps(RenderTextureFormat.ARGBFloat));
    }

    /// <summary>按指定像素格式创建 displacementAndFoam 与 slopeAndJacobian 两张渲染输出贴图。</summary>
    private bool TryCreateOceanMaps(RenderTextureFormat format)
    {
        FilterMode filter = filterOceanMaps ? FilterMode.Trilinear : FilterMode.Bilinear;
        return EnsureTexture(ref displacementAndFoam, resolution, "Ocean Displacement and Foam",
                   format, filter, filterOceanMaps) &&
               EnsureTexture(ref slopeAndJacobian, resolution, "Ocean Slopes, Jacobian and Foam",
                   format, filter, filterOceanMaps, anisoLevel: filterOceanMaps ? 8 : 1);
    }

    /// <summary>检测当前 GPU 是否同时支持指定 RenderTextureFormat 的常规渲染与 Compute 随机写（UAV）。</summary>
    private static bool SupportsRandomWrite(RenderTextureFormat format) =>
        SystemInfo.SupportsRenderTextureFormat(format) &&
        SystemInfo.SupportsRandomWriteOnRenderTextureFormat(format);

    /// <summary>组件禁用或销毁时立即归还共享池引用并释放本波段全部 GPU 纹理。</summary>
    private void OnDisable() => ReleaseResources();

    /// <summary>释放资源时同步清空理论方差缓存。</summary>
    private void ReleaseResources()
    {
        hasSpectrum = false;
        estimatedVariance = 0f;
        if (oceanProperties != null)
            BindOceanMaps(Texture2D.blackTexture, Texture2D.blackTexture, ready: false);

        Release(ref scratch);
        ReleaseTexture(ref packedSpectrum);
        ReleaseTexture(ref dispersionMap);
        ReleaseTexture(ref displacementAndFoam);
        ReleaseTexture(ref slopeAndJacobian);
        ReleaseTexture(ref foamMask);
        ReleaseTexture(ref foamHistoryPrevious);
    }

    internal float EstimateCurrentBandVariance()
    {
        if (hasSpectrum && float.IsFinite(estimatedVariance) && estimatedVariance > 0f)
            return estimatedVariance;

        float g = Mathf.Clamp(gravity, 0.001f, 100f);
        float h = Mathf.Clamp(depth, 0.01f, 100000f);
        float patchLength = GeneratedLengthScale > 0f ? GeneratedLengthScale : Mathf.Clamp(lengthScale, 1f, 100000f);
        int res = Mathf.Clamp(Mathf.ClosestPowerOfTwo(resolution), 8, 1024);
        float low = Mathf.Max(0f, lowCutoff);
        float high = Mathf.Max(low, highCutoff);
        float blend = Mathf.Clamp(bandBlend, 0f, 0.4f);
        Vector4 primaryShape = useWindSpectrum
            ? primaryWind.Shape(g)
            : new Vector4(Mathf.Clamp(scale, 0f, 10000f), Mathf.Clamp(alpha, 0.0001f, 0.1f),
                Mathf.Clamp(peakOmega, 0.1f, 5f), Mathf.Clamp(gamma, 1f, 10f));
        float primaryFade = useWindSpectrum
            ? Mathf.Clamp(primaryWind.shortWavesFade, 0f, 100f)
            : Mathf.Clamp(shortWavesFade, 0f, 100f);
        Vector4 secondaryShape = secondaryWind.Shape(g);
        float secondaryFade = Mathf.Clamp(secondaryWind.shortWavesFade, 0f, 100f);
        return ComputeBandVariance(g, h, patchLength, res, low, high, blend,
            primaryShape, primaryFade, secondaryShape, secondaryFade);
    }

    internal static float ComputeBandVariance(float gravity, float depth, float lengthScale, int resolution,
        float lowCutoff, float highCutoff, float bandBlend,
        Vector4 primaryShape, float primaryShortFade, Vector4 secondaryShape, float secondaryShortFade)
    {
        if (lengthScale <= 0f || resolution < 8)
            return 0f;

        float deltaK = 2f * Mathf.PI / lengthScale;
        float lowStart = lowCutoff * (1f - bandBlend);
        float highEnd = highCutoff * (1f + bandBlend);
        float kMin = Mathf.Max(lowStart, 0.5f * deltaK);
        float kMax = Mathf.Min(highEnd, 0.5f * resolution * deltaK);
        if (kMax <= kMin || !float.IsFinite(kMin) || !float.IsFinite(kMax))
            return 0f;

        const int sampleCount = 32;
        double logMin = Math.Log(kMin);
        double logMax = Math.Log(kMax);
        double dLogK = (logMax - logMin) / sampleCount;
        double variance = 0d;

        for (int i = 0; i < sampleCount; i++)
        {
            float k = (float)Math.Exp(logMin + (i + 0.5d) * dLogK);
            float dk = (float)(k * dLogK);
            float kh = k * depth;
            float decay = Mathf.Exp(-2f * kh);
            float denom = 1f + decay;
            float tanhKh = (1f - decay) / denom;
            float sech2 = 4f * decay / (denom * denom);
            float omega = Mathf.Sqrt(gravity * k * tanhKh);
            if (omega <= 1e-6f)
                continue;

            float dOmegaDk = gravity * (tanhKh + kh * sech2) / (2f * omega);
            float bandMask = 1f;
            if (bandBlend > 0f && lowCutoff > 0f)
                bandMask *= SmoothStep(lowStart, lowCutoff * (1f + bandBlend), k);
            if (bandBlend > 0f && highCutoff > 0f)
                bandMask *= 1f - SmoothStep(highCutoff * (1f - bandBlend), highEnd, k);
            if (bandMask <= 0f)
                continue;

            float tma = EvaluateTMACorrection(omega, depth, gravity);
            float density = EvaluateJonswap1D(omega, primaryShape, gravity, tma) * EvaluateShortWaveFade(k, primaryShortFade);
            if (secondaryShape.x > 0f)
                density += EvaluateJonswap1D(omega, secondaryShape, gravity, tma) * EvaluateShortWaveFade(k, secondaryShortFade);

            variance += bandMask * density * Math.Abs(dOmegaDk) * dk;
        }

        return float.IsFinite((float)variance) ? Mathf.Max(0f, (float)variance) : 0f;
    }

    private static float EvaluateTMACorrection(float omega, float depth, float gravity)
    {
        float omegaH = omega * Mathf.Sqrt(depth / gravity);
        if (omegaH <= 1f)
            return 0.5f * omegaH * omegaH;
        if (omegaH < 2f)
        {
            float d = 2f - omegaH;
            return 1f - 0.5f * d * d;
        }

        return 1f;
    }

    private static float EvaluateJonswap1D(float omega, Vector4 shape, float gravity, float tma)
    {
        if (shape.x <= 0f)
            return 0f;

        float peakOmega = shape.z;
        float sigma = omega <= peakOmega ? 0.07f : 0.09f;
        float peakDistance = (omega / peakOmega - 1f) / sigma;
        float r = Mathf.Exp(-0.5f * peakDistance * peakDistance);
        float invOmega = 1f / omega;
        float invOmega2 = invOmega * invOmega;
        float ratio = peakOmega * invOmega;
        float ratio2 = ratio * ratio;
        return shape.x * tma * shape.y * gravity * gravity
            * (invOmega2 * invOmega2 * invOmega)
            * Mathf.Exp(-1.25f * ratio2 * ratio2)
            * Mathf.Pow(Mathf.Abs(shape.w), r);
    }

    private static float EvaluateShortWaveFade(float k, float shortWavesFade)
    {
        float scaled = shortWavesFade * k;
        return Mathf.Exp(-scaled * scaled / 10000f);
    }

    private static float SmoothStep(float edge0, float edge1, float x)
    {
        if (edge1 <= edge0)
            return x < edge0 ? 0f : 1f;
        float t = Mathf.Clamp01((x - edge0) / (edge1 - edge0));
        return t * t * (3f - 2f * t);
    }

    /// <summary>
    /// 封装单个 Compute Shader Kernel 的索引与编译期线程组大小，避免每帧重复查询线程组尺寸。
    /// </summary>
    private readonly struct Kernel
    {
        /// <summary>ComputeShader.FindKernel 返回的整数内核索引。</summary>
        public readonly int Index;

        /// <summary>该 Kernel 的 X/Y 维度每组线程数（例如 [numthreads(8, 8, 1)] 对应 8, 8）。</summary>
        private readonly int threadsX, threadsY;

        public bool IsValid => Index >= 0 && threadsX > 0 && threadsY > 0;

        /// <summary>保存已校验的 Kernel 索引和线程组尺寸。</summary>
        public Kernel(int index, int threadsX, int threadsY)
        {
            Index = index;
            this.threadsX = threadsX;
            this.threadsY = threadsY;
        }

        /// <summary>按向上取整的线程组数量，对 size × size 二维网格派发当前 Kernel。</summary>
        public void DispatchGrid(ComputeShader shader, int size)
        {
            if (IsValid)
                shader.Dispatch(Index, (size + threadsX - 1) / threadsX, (size + threadsY - 1) / threadsY, 1);
        }
    }

    /// <summary>
    /// 静态预缓存 Compute Shader 与预览 Shader 使用的全部属性 ID，消除每帧字符串哈希查找开销。
    /// </summary>
    private static class ShaderIds
    {
        // 单层预览材质属性 ID
        public static readonly int DisplacementAndFoam = Shader.PropertyToID("_DisplacementAndFoam");
        public static readonly int SlopeAndJacobian = Shader.PropertyToID("_SlopeAndJacobian");
        public static readonly int OceanGrid = Shader.PropertyToID("_OceanGrid");

        // 网格与物理环境参数 ID
        public static readonly int Resolution = Shader.PropertyToID("_Resolution");
        public static readonly int LengthScale = Shader.PropertyToID("_LengthScale");
        public static readonly int Gravity = Shader.PropertyToID("_Gravity");
        public static readonly int Depth = Shader.PropertyToID("_Depth");
        public static readonly int Seed = Shader.PropertyToID("_Seed");

        // 双风谱与波段截止参数 ID
        public static readonly int PrimaryShape = Shader.PropertyToID("_PrimaryShape");
        public static readonly int PrimarySpreading = Shader.PropertyToID("_PrimarySpreading");
        public static readonly int SecondaryShape = Shader.PropertyToID("_SecondaryShape");
        public static readonly int SecondarySpreading = Shader.PropertyToID("_SecondarySpreading");
        public static readonly int BandBlend = Shader.PropertyToID("_BandBlend");
        public static readonly int LowCutoff = Shader.PropertyToID("_LowCutoff");
        public static readonly int HighCutoff = Shader.PropertyToID("_HighCutoff");

        // 初始化与共轭打包纹理槽位 ID
        public static readonly int InitialSpectrum = Shader.PropertyToID("_InitialSpectrum");
        public static readonly int InitialSpectrumInput = Shader.PropertyToID("_InitialSpectrumInput");
        public static readonly int PackedSpectrum = Shader.PropertyToID("_PackedSpectrum");
        public static readonly int PackedSpectrumInput = Shader.PropertyToID("_PackedSpectrumInput");
        public static readonly int Dispersion = Shader.PropertyToID("_Dispersion");
        public static readonly int DispersionInput = Shader.PropertyToID("_DispersionInput");

        // 逐帧频域演化、打包与 IFFT 槽位 ID
        public static readonly int SpectrumTime = Shader.PropertyToID("_SpectrumTime");
        public static readonly int PackedDisplacementSpectrum = Shader.PropertyToID("_PackedDisplacementSpectrum");
        public static readonly int PackedDerivativeSpectrum = Shader.PropertyToID("_PackedDerivativeSpectrum");
        public static readonly int IfftInput = Shader.PropertyToID("_IfftInput");
        public static readonly int IfftOutput = Shader.PropertyToID("_IfftOutput");

        // 空间贴图组装与 Jacobian 泡沫参数 ID
        public static readonly int WaveSharpness = Shader.PropertyToID("_WaveSharpness");
        public static readonly int FoamBias = Shader.PropertyToID("_FoamBias");
        public static readonly int FoamPower = Shader.PropertyToID("_FoamPower");
        public static readonly int FoamAdd = Shader.PropertyToID("_FoamAdd");
        public static readonly int FoamDecayRate = Shader.PropertyToID("_FoamDecayRate");
        public static readonly int FoamStep = Shader.PropertyToID("_FoamStep");
        public static readonly int ResetFoam = Shader.PropertyToID("_ResetFoam");
        public static readonly int SpatialDisplacementInput = Shader.PropertyToID("_SpatialDisplacementInput");
        public static readonly int SpatialDerivativesInput = Shader.PropertyToID("_SpatialDerivativesInput");
        public static readonly int FoamHistory = Shader.PropertyToID("_FoamHistory");
        public static readonly int FoamHistoryInput = Shader.PropertyToID("_FoamHistoryInput");
        public static readonly int FoamAdvectionOffset = Shader.PropertyToID("_FoamAdvectionOffset");
    }
}
