using System;
using System.Reflection;
using NUnit.Framework;
using UnityEngine.TestTools.Constraints;
using Water.Editor;
using Water.Ocean;
using Is = NUnit.Framework.Is;

namespace Water.Tests.EditMode
{
    public sealed class OceanPerfBenchmarkDriverEditModeTests
    {
        [Test]
        public void ReadRecorderMillisecondsPreservesValidZeroAndFlagsInvalid()
        {
            Assert.That(OceanPerfBenchmarkDriver.ReadRecorderMilliseconds(valid: true, rawNanoseconds: 0L),
                Is.EqualTo(0.0).Within(1e-12));
            Assert.That(OceanPerfBenchmarkDriver.ReadRecorderMilliseconds(valid: true, rawNanoseconds: 250_000L),
                Is.EqualTo(0.25).Within(1e-9));
            Assert.That(OceanPerfBenchmarkDriver.ReadRecorderMilliseconds(valid: false, rawNanoseconds: 500_000L),
                Is.EqualTo(-1.0));
        }

        [Test]
        public void IsFreshFrameTimingRejectsDuplicateAndEmptySamples()
        {
            ulong lastStamp = 0UL;
            Assert.That(OceanPerfBenchmarkDriver.IsFreshFrameTiming(0u, 100UL, ref lastStamp), Is.False);
            Assert.That(OceanPerfBenchmarkDriver.IsFreshFrameTiming(1u, 100UL, ref lastStamp), Is.True);
            Assert.That(lastStamp, Is.EqualTo(100UL));
            Assert.That(OceanPerfBenchmarkDriver.IsFreshFrameTiming(1u, 100UL, ref lastStamp), Is.False);
            Assert.That(OceanPerfBenchmarkDriver.IsFreshFrameTiming(1u, 200UL, ref lastStamp), Is.True);
            Assert.That(lastStamp, Is.EqualTo(200UL));
        }

        [Test]
        public void SampleRowIsPureValueTypeWithoutReferenceFieldsForZeroGcCapture()
        {
            Type rowType = typeof(OceanPerfBenchmarkDriver.SampleRow);
            Assert.That(rowType.IsValueType, Is.True);
            FieldInfo[] fields = rowType.GetFields(BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic);
            Assert.That(fields.Length, Is.GreaterThanOrEqualTo(16));
            foreach (FieldInfo field in fields)
                Assert.That(field.FieldType.IsValueType, Is.True, $"Reference field '{field.Name}' would allocate/box during capture.");
        }

        [Test]
        public void RecordSampleLoop_AllocatesZeroManagedBytes()
        {
            // Guards C-14: proves the preallocated SampleRow[] hot measurement loop performs
            // zero boxing, zero string formatting, and zero heap allocations across 240 frames.
            const int frames = 240;
            var buffer = new OceanPerfBenchmarkDriver.SampleRow[frames + 2];
            int count = 0;

            // Warmup JIT & static paths once before measuring allocations
            OceanPerfBenchmarkDriver.AppendSample(buffer, ref count, new OceanPerfBenchmarkDriver.SampleRow(
                1, 0, 0, 1, 3.85, 4.10, 1.50, 1.10, 0.40, 0.0, 0.0, 0.0, 120, 45, 90, 250000, 180000));

            TestDelegate hotLoop = () =>
            {
                for (int i = 0; i < frames; ++i)
                {
                    double dxgi = OceanPerfBenchmarkDriver.ReadRecorderMilliseconds(valid: true, rawNanoseconds: 0L);
                    double gfx = OceanPerfBenchmarkDriver.ReadRecorderMilliseconds(valid: true, rawNanoseconds: 12_500L);
                    var row = new OceanPerfBenchmarkDriver.SampleRow(
                        1, 1, i, 1, 3.80, 4.05, 1.48, 1.08, 0.39, 0.0, dxgi, gfx, 120, 45, 90, 250000, 180000);
                    OceanPerfBenchmarkDriver.AppendSample(buffer, ref count, in row);
                }
            };

            Assert.That(hotLoop, UnityEngine.TestTools.Constraints.Is.Not.AllocatingGCMemory());
            Assert.That(count, Is.EqualTo(frames + 1));
        }

        [Test]
        public void SupportedTargetsValidateKnownAndRejectUnknown()
        {
            Assert.That(OceanPerfBenchmarkDriver.IsSupportedTarget("aa"), Is.True);
            Assert.That(OceanPerfBenchmarkDriver.IsSupportedTarget("taa"), Is.True);
            Assert.That(OceanPerfBenchmarkDriver.IsSupportedTarget("ssao_half"), Is.True);
            Assert.That(OceanPerfBenchmarkDriver.IsSupportedTarget("nonexistent_target"), Is.False);
        }

        [Test]
        public void PerfBuildToolExposesStrictZeroParameterCliEntrypoint()
        {
            MethodInfo cli = typeof(OceanPerfBuildTool).GetMethod(
                nameof(OceanPerfBuildTool.BuildStandaloneDevPlayerCli),
                BindingFlags.Public | BindingFlags.Static);
            Assert.That(cli, Is.Not.Null);
            Assert.That(cli.ReturnType, Is.EqualTo(typeof(void)));
            Assert.That(cli.GetParameters().Length, Is.Zero);
        }
    }
}
