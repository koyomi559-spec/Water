using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;
using Unity.Collections;
using UnityEngine;
using UnityEngine.Rendering;
#if UNITY_EDITOR
using UnityEditor;
#endif

namespace Water.Ocean
{
    [StructLayout(LayoutKind.Sequential)]
    public struct BuoyancyProbeInput
    {
        public Vector4 worldXZRadiusMip;
    }

    [StructLayout(LayoutKind.Sequential)]
    public struct BuoyancyProbeOutput
    {
        public Vector4 heightDispFoam;
        public Vector4 normalAndFpiShift;
    }

    public sealed class OceanBuoyancyQueryManager : IDisposable
    {
        public const int MaxProbes = 256;
        public const int RingSlotCount = 3;
        public const float MaxExtrapolationSeconds = 0.05f;

        internal const int InputStride = 16;
        internal const int OutputStride = 32;
        private const int Threads = 64;
        private const string KernelName = "CS_QueryBuoyancyProbes";
        private static readonly int InputId = Shader.PropertyToID("_BuoyancyProbeInputs");
        private static readonly int OutputId = Shader.PropertyToID("_BuoyancyProbeOutputs");
        private static readonly int OffsetId = Shader.PropertyToID("_ProbeOffset");
        private static readonly int CountId = Shader.PropertyToID("_ProbeCount");
        private static readonly int SeaLevelId = Shader.PropertyToID("_SeaLevelY");
        private static readonly int TilingId = Shader.PropertyToID("_BandTiling");
        private static readonly int TexelOffsetId = Shader.PropertyToID("_BandTexelOffset");
        private static readonly int DensityId = Shader.PropertyToID("_BandTexelsPerMeter");
        private static readonly int WeightId = Shader.PropertyToID("_BandWeight");
        private static readonly int CoastTexId = Shader.PropertyToID("_OceanCoastalFieldTex");
        private static readonly int CoastParamsId = Shader.PropertyToID("_OceanCoastalFieldParams");

        private static readonly int[] CoastAndShoreIds =
        {
            Shader.PropertyToID("_OceanCoastalFieldBounds"), Shader.PropertyToID("_OceanCoastalWaveParams"),
            Shader.PropertyToID("_OceanShoreDampZone"), Shader.PropertyToID("_OceanShoreDampParams")
        };

        private static readonly int[] DisplacementIds =
        {
            Shader.PropertyToID("_OceanBuoyDisp0"), Shader.PropertyToID("_OceanBuoyDisp1"),
            Shader.PropertyToID("_OceanBuoyDisp2")
        };

        private static readonly List<OceanBuoyancyQueryManager> Instances = new List<OceanBuoyancyQueryManager>();
        private static OceanBuoyancyQueryManager shared;
#if UNITY_EDITOR
        private static ComputeShader editorShader;
#endif

        private readonly ComputeShader injectedShader;
        private readonly RingSlot[] slots = new RingSlot[RingSlotCount];
        private readonly BuoyancyProbeInput[] upload = new BuoyancyProbeInput[MaxProbes];
        private readonly QueryHistory standaloneHistory = new QueryHistory();
        private BuoyancyProbeOutput[] syncReadback;
        private ComputeBuffer inputBuffer;
        private ComputeBuffer syncOutput;
        private RingSlot batch;
        private int nextSlot;
        private int lastSubmittedFrame = -1;
        private long sequence;
        private bool disposed;

        static OceanBuoyancyQueryManager()
        {
#if UNITY_EDITOR
            AssemblyReloadEvents.beforeAssemblyReload += ReleaseAll;
#endif
            Application.quitting += ReleaseAll;
        }

        public OceanBuoyancyQueryManager(ComputeShader computeShader = null)
        {
            injectedShader = computeShader;
            Instances.Add(this);
        }

        internal static OceanBuoyancyQueryManager Shared => shared ??= new OceanBuoyancyQueryManager();

        internal static void ReleaseShared() => shared?.Dispose();

        internal static bool TryGetSimulationTime(FFTOceanSurface surface, out double time)
        {
            time = 0;
            if (surface == null || !surface.isActiveAndEnabled || surface.Bands == null)
                return false;

            bool found = false;
            for (int i = 0; i < Mathf.Min(3, surface.Bands.Count); i++)
            {
                InitialSpectrumGenerator band = surface.Bands[i];
                if (band == null || !band.isActiveAndEnabled)
                    continue;

                if (!IsBandReady(band))
                {
                    if (surface.BandWeights[i] > 0f)
                        return false;
                    continue;
                }

                if (!found)
                {
                    time = band.SimulationTime;
                    found = true;
                }
            }

            return found;
        }

        private static bool IsBandReady(InitialSpectrumGenerator band) =>
            band.HasSpectrum && float.IsFinite(band.GeneratedLengthScale) && band.GeneratedLengthScale > 0f
            && band.DisplacementAndFoam != null && band.DisplacementAndFoam.IsCreated();

        public int ScheduleAsyncQuery(FFTOceanSurface surface, double simulationTime,
            ReadOnlySpan<BuoyancyProbeInput> inputs)
        {
            if (!Application.isPlaying || !BeginAsyncBatch(Time.frameCount))
                return 0;

            int count = AppendAsyncQuery(surface, simulationTime, inputs, standaloneHistory);
            SubmitAsyncBatch();
            return count;
        }

        public int CopyLatestResults(double simulationTime, Span<BuoyancyProbeOutput> outputs)
        {
            int count = Math.Min(outputs.Length, standaloneHistory.Count);
            for (int i = 0; i < count; i++)
                outputs[i] = standaloneHistory.Sample(i, simulationTime);
            return count;
        }

        // The runtime enters here once per frame. EditMode tests drive the same ring directly.
        internal bool BeginAsyncBatch(int frame)
        {
            if (disposed || batch != null || frame == lastSubmittedFrame || !SystemInfo.supportsAsyncGPUReadback
                || !SystemInfo.supportsComputeShaders)
                return false;

            for (int i = 0; i < RingSlotCount; i++)
            {
                int index = (nextSlot + i) % RingSlotCount;
                RingSlot slot = slots[index] ??= new RingSlot();
                if (slot.Pending)
                    continue;

                batch = slot;
                nextSlot = (index + 1) % RingSlotCount;
                lastSubmittedFrame = frame;
                return true;
            }

            return false;
        }

        internal int AppendAsyncQuery(FFTOceanSurface surface, double simulationTime,
            ReadOnlySpan<BuoyancyProbeInput> inputs, QueryHistory history, ComputeShader computeShader = null)
        {
            if (batch == null)
                return 0;

            int count = Math.Min(inputs.Length, MaxProbes - batch.Count);
            if (count == 0 || !TryBind(surface, simulationTime, computeShader, out ComputeShader shader))
                return 0;

            batch.Buffer ??= new ComputeBuffer(MaxProbes, OutputStride, ComputeBufferType.Structured);
            history.EnsureCapacity(count);
            for (int i = 0; i < count; i++)
                batch.QueryXZ[batch.Count + i] = new Vector2(inputs[i].worldXZRadiusMip.x, inputs[i].worldXZRadiusMip.y);
            Dispatch(shader, inputs, batch.Buffer, batch.Count, count);
            batch.Ranges[batch.RangeCount++] = new ReadbackRange(history, batch.Count, count, simulationTime);
            batch.Count += count;
            return count;
        }

        internal void SubmitAsyncBatch()
        {
            RingSlot slot = batch;
            batch = null;
            if (slot == null || slot.Count == 0)
                return;

            slot.Sequence = ++sequence;
            slot.Pending = true;
            slot.Request = AsyncGPUReadback.Request(slot.Buffer, slot.Count * OutputStride, 0, slot.Complete);
        }

        public int EvaluateSyncForProbe(FFTOceanSurface surface, double simulationTime,
            ReadOnlySpan<BuoyancyProbeInput> inputs, Span<BuoyancyProbeOutput> outputs) =>
            EvaluateSyncForProbe(surface, simulationTime, inputs, outputs, null);

        internal int EvaluateSyncForProbe(FFTOceanSurface surface, double simulationTime,
            ReadOnlySpan<BuoyancyProbeInput> inputs, Span<BuoyancyProbeOutput> outputs, ComputeShader computeShader)
        {
            int count = Math.Min(MaxProbes, Math.Min(inputs.Length, outputs.Length));
            if (count == 0 || !TryBind(surface, simulationTime, computeShader, out ComputeShader shader))
                return 0;

            syncOutput ??= new ComputeBuffer(MaxProbes, OutputStride, ComputeBufferType.Structured);
            syncReadback ??= new BuoyancyProbeOutput[MaxProbes];
            Dispatch(shader, inputs, syncOutput, 0, count);
            syncOutput.GetData(syncReadback, 0, 0, count);
            syncReadback.AsSpan(0, count).CopyTo(outputs);
            return count;
        }

        internal bool CanQueryAsync(FFTOceanSurface surface, ComputeShader computeShader, out double time)
        {
            time = 0d;
            if (disposed || !SystemInfo.supportsAsyncGPUReadback || !SystemInfo.supportsComputeShaders)
                return false;
            ComputeShader shader = ResolveShader(computeShader);
            return shader != null && shader.HasKernel(KernelName) && TryGetSimulationTime(surface, out time);
        }

        private ComputeShader ResolveShader(ComputeShader shader)
        {
            if (shader != null)
                return shader;
            if (injectedShader != null)
                return injectedShader;
#if UNITY_EDITOR
            if (editorShader == null)
                editorShader = AssetDatabase.LoadAssetAtPath<ComputeShader>("Assets/Shader/OceanBuoyancyQuery.compute");
            return editorShader;
#else
            return null;
#endif
        }

        private bool TryBind(FFTOceanSurface surface, double simulationTime, ComputeShader computeShader,
            out ComputeShader shader)
        {
            shader = null;
            if (disposed || !SystemInfo.supportsComputeShaders || !double.IsFinite(simulationTime)
                || Math.Abs(simulationTime) > float.MaxValue || !TryGetSimulationTime(surface, out _))
                return false;

            shader = ResolveShader(computeShader);
            if (shader == null || !shader.HasKernel(KernelName))
                return false;

            int kernel = shader.FindKernel(KernelName);
            Vector4 tiling = default, offsets = default, density = default, weights = default;
            for (int i = 0; i < DisplacementIds.Length; i++)
            {
                InitialSpectrumGenerator band = i < surface.Bands.Count ? surface.Bands[i] : null;
                Texture texture = Texture2D.blackTexture;
                if (band != null && band.isActiveAndEnabled && IsBandReady(band))
                {
                    texture = band.DisplacementAndFoam;
                    tiling[i] = 1f / band.GeneratedLengthScale;
                    offsets[i] = 0.5f / texture.width;
                    density[i] = texture.width * tiling[i];
                    float weight = surface.BandWeights[i];
                    weights[i] = float.IsFinite(weight) ? Mathf.Max(0f, weight) : 0f;
                }

                shader.SetTexture(kernel, DisplacementIds[i], texture);
            }

            Texture coast = Shader.GetGlobalTexture(CoastTexId);
            Vector4 coastalParams = Shader.GetGlobalVector(CoastParamsId);
            if (coast == null || coast.dimension != TextureDimension.Tex2D
                              || (coast is RenderTexture target && !target.IsCreated()))
            {
                coast = Texture2D.blackTexture;
                coastalParams.x = 0f;
            }

            shader.SetTexture(kernel, CoastTexId, coast);
            shader.SetVector(CoastParamsId, coastalParams);
            foreach (int id in CoastAndShoreIds)
                shader.SetVector(id, Shader.GetGlobalVector(id));

            shader.SetFloat(FFTOceanSurface.SimulationTimeId, (float)simulationTime);
            shader.SetFloat(SeaLevelId, surface.transform.position.y);
            shader.SetVector(TilingId, tiling);
            shader.SetVector(TexelOffsetId, offsets);
            shader.SetVector(DensityId, density);
            shader.SetVector(WeightId, weights);
            return true;
        }

        private void Dispatch(ComputeShader shader, ReadOnlySpan<BuoyancyProbeInput> inputs,
            ComputeBuffer output, int offset, int count)
        {
            inputBuffer ??= new ComputeBuffer(MaxProbes, InputStride, ComputeBufferType.Structured);
            inputs.Slice(0, count).CopyTo(upload);
            inputBuffer.SetData(upload, 0, offset, count);

            int kernel = shader.FindKernel(KernelName);
            shader.SetInt(OffsetId, offset);
            shader.SetInt(CountId, count);
            shader.SetBuffer(kernel, InputId, inputBuffer);
            shader.SetBuffer(kernel, OutputId, output);
            shader.Dispatch(kernel, (count + Threads - 1) / Threads, 1, 1);
        }

        public void Dispose()
        {
            if (disposed)
                return;

            disposed = true;
            if (inputBuffer != null)
                AsyncGPUReadback.WaitAllRequests();

            batch = null;
            foreach (RingSlot slot in slots)
                slot?.Release();
            inputBuffer?.Release();
            syncOutput?.Release();
            standaloneHistory.Clear();
            Instances.Remove(this);
            if (shared == this)
                shared = null;
        }

        public static void ReleaseAll()
        {
            while (Instances.Count > 0)
                Instances[Instances.Count - 1].Dispose();
        }

        internal sealed class QueryHistory
        {
            private const double MinVelocityDt = 1e-3;
            private const float MaxWaterVerticalSpeed = 12f;

            private BuoyancyProbeOutput[] latest = Array.Empty<BuoyancyProbeOutput>();
            private Vector2[] latestXZ = Array.Empty<Vector2>();
            private float[] verticalVelocity = Array.Empty<float>();
            private double time;
            private long sequence;

            internal int Count { get; private set; }
            internal int Version { get; private set; }
            internal float WaterVerticalVelocity(int index) => verticalVelocity[index];

            internal void Clear()
            {
                Count = 0;
                sequence = 0;
                Version++;
            }

            internal void EnsureCapacity(int count)
            {
                if (latest.Length >= count)
                    return;
                Array.Resize(ref latest, count);
                Array.Resize(ref latestXZ, count);
                Array.Resize(ref verticalVelocity, count);
            }

            internal BuoyancyProbeOutput Sample(int index, double simulationTime)
            {
                var sample = latest[index];
                float dt = (float)Math.Min(MaxExtrapolationSeconds, Math.Max(0d, simulationTime - time));
                sample.heightDispFoam.x += verticalVelocity[index] * dt;
                return sample;
            }

            internal void Accept(NativeArray<BuoyancyProbeOutput> source, Vector2[] queryXZ,
                ReadbackRange range, long newSequence)
            {
                if (Version != range.Version || sequence >= newSequence)
                    return;

                double dt = range.Time - time;
                for (int i = 0; i < range.Count; i++)
                {
                    var result = source[range.Offset + i];
                    Vector2 posXZ = queryXZ != null ? queryXZ[range.Offset + i] : Vector2.zero;
                    float speed = 0f;
                    if (i < Count && dt >= MinVelocityDt)
                    {
                        float dh = result.heightDispFoam.x - latest[i].heightDispFoam.x;
                        // 扣除移动探针横移带来的对流高度变化 dot(ΔXZ, ∇h)，避免物质导数捏造假垂向水速（C-40）。
                        Vector2 deltaXZ = posXZ - latestXZ[i];
                        Vector3 avgNormal = (Vector3)result.normalAndFpiShift + (Vector3)latest[i].normalAndFpiShift;
                        if (avgNormal.y > 0.25f)
                        {
                            float invY = 1f / avgNormal.y;
                            Vector2 slope = new Vector2(-avgNormal.x * invY, -avgNormal.z * invY);
                            dh -= Vector2.Dot(deltaXZ, slope);
                        }
                        speed = Mathf.Clamp((float)(dh / dt), -MaxWaterVerticalSpeed, MaxWaterVerticalSpeed);
                    }
                    verticalVelocity[i] = float.IsFinite(speed) ? speed : 0f;
                    latest[i] = result;
                    latestXZ[i] = posXZ;
                }

                Count = range.Count;
                time = range.Time;
                sequence = newSequence;
            }
        }

        internal readonly struct ReadbackRange
        {
            internal readonly QueryHistory History;
            internal readonly int Offset, Count, Version;
            internal readonly double Time;

            internal ReadbackRange(QueryHistory history, int offset, int count, double time)
            {
                History = history;
                Offset = offset;
                Count = count;
                Version = history.Version;
                Time = time;
            }
        }

        private sealed class RingSlot
        {
            internal readonly ReadbackRange[] Ranges = new ReadbackRange[MaxProbes];
            internal readonly Vector2[] QueryXZ = new Vector2[MaxProbes];
            internal readonly Action<AsyncGPUReadbackRequest> Complete;
            internal ComputeBuffer Buffer;
            internal AsyncGPUReadbackRequest Request;
            internal bool Pending;
            internal int Count, RangeCount;
            internal long Sequence;

            internal RingSlot() => Complete = OnComplete;

            private void OnComplete(AsyncGPUReadbackRequest request)
            {
                if (!request.hasError)
                {
                    var data = request.GetData<BuoyancyProbeOutput>();
                    for (int i = 0; i < RangeCount; i++)
                        Ranges[i].History.Accept(data, QueryXZ, Ranges[i], Sequence);
                }

                Clear();
            }

            private void Clear()
            {
                Array.Clear(Ranges, 0, RangeCount);
                Count = 0;
                RangeCount = 0;
                Pending = false;
                Request = default;
            }

            internal void Release()
            {
                Clear();
                Buffer?.Release();
                Buffer = null;
            }
        }
    }
}
