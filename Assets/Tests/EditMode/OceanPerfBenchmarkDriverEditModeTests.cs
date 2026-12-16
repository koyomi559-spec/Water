using System;
using System.Reflection;
using NUnit.Framework;
using Water.Editor;
using Water.Ocean;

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
