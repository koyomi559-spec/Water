using System.Collections.Generic;
using UnityEngine;
using Object = UnityEngine.Object;

/// <summary>
/// 按分辨率共享的 FFT 海洋瞬态计算纹理池。
/// <para>
/// 作用：四个海洋频段（Band）在主线程上按顺序依次提交 GPU 计算命令，
/// 帧内频域打包、横纵 IFFT 中间结果和空间场输出都不需要跨波段同时保留，
/// 因此同一分辨率下的所有波段可以共用这一套 5 张 ARGBFloat 临时纹理，大幅节省显存。
/// 通过引用计数（users）自动管理创建与释放。
/// </para>
/// </summary>
internal sealed class SpectrumScratchSet
{
    /// <summary>
    /// 5 张瞬态计算纹理的槽位枚举。
    /// </summary>
    internal enum ScratchMap
    {
        /// <summary>频域打包位移场：RG = Dx + i·Dz，BA = H + i·(∂Dz/∂x)。</summary>
        PackedDisplacement,
        /// <summary>频域打包偏导场：RG = ∂H/∂x + i·∂H/∂z，BA = ∂Dx/∂x + i·∂Dz/∂z。</summary>
        PackedDerivative,
        /// <summary>横向 IFFT 输出 / 纵向 IFFT 输入的中间缓冲；初始化阶段也临时复用它来存放初始频谱 H0。</summary>
        IfftIntermediate,
        /// <summary>二维 IFFT 完成后的空间位移场：RGBA = (Dx, Dz, H, ∂Dz/∂x)。</summary>
        SpatialDisplacement,
        /// <summary>二维 IFFT 完成后的空间偏导场：RGBA = (∂H/∂x, ∂H/∂z, ∂Dx/∂x, ∂Dz/∂z)。</summary>
        SpatialDerivatives
    }

    // 多个波段在同一个图形队列上串行提交命令，因此每个分辨率只需要一套工作纹理。
    /// <summary>全局共享池：键为频谱分辨率（如 256），值为对应的临时纹理集合。</summary>
    private static readonly Dictionary<int, SpectrumScratchSet> Pool = new();

    /// <summary>5 张临时 RenderTexture 的调试名称（与 ScratchMap 枚举顺序一一对应）。</summary>
    private static readonly string[] Names =
    {
        "FFT Scratch Packed Displacement", "FFT Scratch Packed Derivatives", "FFT Scratch IFFT Intermediate",
        "FFT Scratch Spatial Displacement", "FFT Scratch Spatial Derivatives"
    };

    /// <summary>实际持有的 5 张 ARGBFloat 临时 RenderTexture 数组。</summary>
    private readonly RenderTexture[] maps = new RenderTexture[Names.Length];

    /// <summary>当前纹理集合对应的正方形边长分辨率（如 256 表示 256×256）。</summary>
    internal readonly int Size;

    /// <summary>引用计数：记录当前有多少个 InitialSpectrumGenerator 实例正在使用这套临时纹理。</summary>
    private int users;

    /// <summary>是否已退役销毁（例如域重载/子系统重置或引用归零释放后为 true）。</summary>
    internal bool Retired { get; private set; }

    /// <summary>按 ScratchMap 枚举索引获取对应的临时 RenderTexture。</summary>
    internal RenderTexture this[ScratchMap map] => maps[(int)map];

    /// <summary>私有构造函数，仅通过 Acquire 静态工厂按分辨率创建。</summary>
    private SpectrumScratchSet(int size) => Size = size;

    /// <summary>
    /// 按分辨率借用一套共享临时纹理，并将引用计数加 1。
    /// 若池中尚无该分辨率的集合，则新建并加入池中。
    /// </summary>
    internal static SpectrumScratchSet Acquire(int size)
    {
        if (!Pool.TryGetValue(size, out var set))
        {
            set = new SpectrumScratchSet(size);
            Pool.Add(size, set);
        }
        set.users++;
        return set;
    }

    /// <summary>
    /// 归还借用的临时纹理集合并将调用方引用置空。
    /// 当引用计数减至 0 时，从池中移除并立即释放所有 GPU 纹理资源。
    /// </summary>
    internal static void Release(ref SpectrumScratchSet set)
    {
        if (set != null && !set.Retired && --set.users == 0)
        {
            Pool.Remove(set.Size);
            set.Dispose();
        }
        set = null;
    }

    /// <summary>
    /// 在 Unity 进入 Play Mode（即使关闭 Domain Reload）时自动清理静态纹理池，防止显存泄漏。
    /// </summary>
    [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.SubsystemRegistration)]
    private static void ResetPool()
    {
        foreach (var set in Pool.Values)
            set.Dispose();
        Pool.Clear();
    }

    /// <summary>
    /// 检查 5 张临时纹理是否全部存在且已在 GPU 上创建（用于处理图形设备重置或 RT 丢失）。
    /// </summary>
    internal bool IsReady
    {
        get
        {
            foreach (RenderTexture map in maps)
                if (!IsCreated(map))
                    return false;
            return true;
        }
    }

    /// <summary>
    /// 确保 5 张临时纹理全部创建就绪；只要有任意一张创建失败就返回 false。
    /// </summary>
    internal bool EnsureCreated()
    {
        for (int i = 0; i < maps.Length; i++)
            if (!EnsureTexture(ref maps[i], Size, Names[i]))
                return false;
        return true;
    }

    /// <summary>
    /// 标记当前集合已退役并释放全部 5 张临时纹理。
    /// </summary>
    private void Dispose()
    {
        Retired = true;
        for (int i = 0; i < maps.Length; i++)
            ReleaseTexture(ref maps[i]);
    }

    /// <summary>判断一张 RenderTexture 是否非空且底层 GPU 资源已创建。</summary>
    internal static bool IsCreated(RenderTexture texture) => texture != null && texture.IsCreated();

    /// <summary>
    /// 确保目标 RenderTexture 符合指定尺寸、格式和 Mipmap 要求并完成 GPU 创建。
    /// 若现有纹理规格不匹配，会先释放再重新创建。
    /// </summary>
    /// <param name="texture">待检查或创建的纹理引用。</param>
    /// <param name="size">纹理宽高（正方形）。</param>
    /// <param name="name">纹理调试名称。</param>
    /// <param name="format">像素格式，默认全精度 ARGBFloat。</param>
    /// <param name="filter">采样过滤模式，默认 Point（频域/计算纹理无需插值）。</param>
    /// <param name="mipMaps">是否启用多级渐远纹理（Mipmap）。</param>
    /// <param name="anisoLevel">各向异性过滤级别。</param>
    internal static bool EnsureTexture(ref RenderTexture texture, int size, string name,
        RenderTextureFormat format = RenderTextureFormat.ARGBFloat, FilterMode filter = FilterMode.Point,
        bool mipMaps = false, int anisoLevel = 1)
    {
        anisoLevel = Mathf.Clamp(anisoLevel, 0, 16);
        // 若已有纹理的分配或采样设置不匹配，先彻底释放旧纹理
        if (texture != null && (texture.width != size || texture.height != size ||
            texture.format != format || texture.useMipMap != mipMaps ||
            texture.filterMode != filter || texture.anisoLevel != anisoLevel))
            ReleaseTexture(ref texture);

        // 按线性颜色空间、可随机写入（UAV）、循环平铺（Repeat）创建计算用纹理
        if (texture == null)
        {
            texture = new RenderTexture(size, size, 0, format, RenderTextureReadWrite.Linear)
            {
                name = name,
                hideFlags = HideFlags.HideAndDontSave,
                enableRandomWrite = true,
                filterMode = filter,
                anisoLevel = anisoLevel,
                wrapMode = TextureWrapMode.Repeat,
                useMipMap = mipMaps,
                autoGenerateMips = false
            };
        }
        return texture.IsCreated() || texture.Create();
    }

    /// <summary>
    /// 安全释放并销毁一张运行时 RenderTexture，并将引用置空（兼容编辑模式与运行模式）。
    /// </summary>
    internal static void ReleaseTexture(ref RenderTexture texture)
    {
        if (texture == null)
            return;
        texture.Release();
        if (Application.isPlaying)
            Object.Destroy(texture);
        else
            Object.DestroyImmediate(texture);
        texture = null;
    }
}
