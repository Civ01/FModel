using CUE4Parse.UE4.Objects.Engine.Curves;
using Xunit;
using static CUE4Parse.UE4.Objects.Engine.Curves.ERichCurveExtrapolation;
using static CUE4Parse.UE4.Objects.Engine.Curves.ERichCurveInterpMode;
using static FModel.Tests.CurveTestUtil;

namespace FModel.Tests;

/// <summary>
/// FRichCurve.Eval must match the engine (RealCurve.cpp, RichCurve.cpp, CurveEvaluation.cpp). The expected values of the "Engine" tests come
/// from the engine's own code, compiled for 4.23, 4.27, 5.1, 5.4, 5.6 and 5.8; they are the same in all of them unless noted.
/// </summary>
public class CurveEvaluationTests
{
    private const int Precision = 4;

    [Theory]
    [InlineData(1.5f, 0.5f)]
    [InlineData(2.25f, 0.25f)]
    [InlineData(-0.25f, 0.75f)]
    [InlineData(-1.75f, 0.25f)]
    public void Cycle_RepeatsTheKeyRange(float time, float expected)
    {
        var curve = Curve(RCCE_Cycle, RCCE_Cycle, Key(0, 0), Key(1, 1));
        Assert.Equal(expected, curve.Eval(time), Precision);
    }

    [Theory]
    [InlineData(1.5f, 1.5f)]
    [InlineData(2.5f, 2.5f)]
    [InlineData(-0.5f, -0.5f)]
    public void CycleWithOffset_AccumulatesTheValueDelta(float time, float expected)
    {
        var curve = Curve(RCCE_CycleWithOffset, RCCE_CycleWithOffset, Key(0, 0), Key(1, 1));
        Assert.Equal(expected, curve.Eval(time), Precision);
    }

    [Theory]
    [InlineData(1.25f, 0.75f)]
    [InlineData(2.25f, 0.25f)]
    [InlineData(-0.25f, 0.25f)]
    public void Oscillate_MirrorsEveryOtherCycle(float time, float expected)
    {
        var curve = Curve(RCCE_Oscillate, RCCE_Oscillate, Key(0, 0), Key(1, 1));
        Assert.Equal(expected, curve.Eval(time), Precision);
    }

    [Fact]
    public void Linear_UsesTheSlopeOfTheEdgeKeys()
    {
        var curve = Curve(RCCE_Linear, RCCE_Linear, Key(0, 0), Key(1, 2));
        Assert.Equal(4f, curve.Eval(2f), Precision);
        Assert.Equal(-2f, curve.Eval(-1f), Precision);
    }

    [Fact]
    public void Constant_HoldsTheEdgeValues()
    {
        var curve = Curve(RCCE_Constant, RCCE_Constant, Key(0, 3), Key(1, 5));
        Assert.Equal(5f, curve.Eval(10f), Precision);
        Assert.Equal(3f, curve.Eval(-10f), Precision);
    }

    [Fact]
    public void Cycle_WithZeroDuration_DoesNotThrow()
    {
        var curve = Curve(RCCE_Cycle, RCCE_Cycle, Key(1, 2), Key(1, 2));
        Assert.Equal(2f, curve.Eval(5f), Precision);
        Assert.Equal(2f, curve.Eval(-5f), Precision);
    }

    [Theory]
    [InlineData(0f, 1f)]
    [InlineData(0.999f, 1f)]
    [InlineData(1f, 2f)]
    [InlineData(2f, 3f)]
    public void ConstantKeys_HoldUntilTheNextKeyTime(float time, float expected)
    {
        var curve = Curve(RCCE_Constant, RCCE_Constant, Key(0, 1, RCIM_Constant), Key(1, 2, RCIM_Constant), Key(2, 3, RCIM_Constant));
        Assert.Equal(expected, curve.Eval(time), Precision);
    }

    [Theory]
    [InlineData(-4f, 1.5f)]
    [InlineData(-3f, 0f)]
    [InlineData(-1.25f, 2.46094f)]
    [InlineData(0f, 1f)]
    [InlineData(3f, 0f)]
    [InlineData(4.5f, 1.4375f)]
    [InlineData(6f, -1f)]
    [InlineData(7f, 0f)]
    public void Engine_CubicWithExtrapolation(float time, float expected)
    {
        var curve = Curve(RCCE_Oscillate, RCCE_CycleWithOffset, Key(0, 1, RCIM_Cubic, 0, 2), Key(1, 2, RCIM_Cubic, -1, 3), Key(3, 0, RCIM_Cubic, 1));
        Assert.Equal(expected, curve.Eval(time), Precision);
    }

    private const ERichCurveTangentWeightMode Both = ERichCurveTangentWeightMode.RCTWM_WeightedBoth;

    /// <summary>From 4.26 on; older engines ignore the weights.</summary>
    [Theory]
    [InlineData(0f, 0f)]
    [InlineData(0.1f, 0.20059f)]
    [InlineData(0.25f, 0.488f)]
    [InlineData(0.5f, 0.8745f)]
    [InlineData(0.75f, 1.07468f)]
    [InlineData(0.999f, 1.001f)]
    [InlineData(1f, 1f)]
    [InlineData(2f, 1f)]
    public void Engine_WeightedTangents(float time, float expected)
    {
        var curve = Curve(RCCE_Constant, RCCE_Constant, Key(0, 0, RCIM_Cubic, 0, 2, Both, 0, 0.6f), Key(1, 1, RCIM_Cubic, -1, 0, Both, 0.5f));
        Assert.Equal(expected, curve.Eval(time), Precision);
    }

    [Fact]
    public void Engine_WeightedTangents_EndOnTheLastKey()
    {
        var curve = Curve(RCCE_Constant, RCCE_Constant, Key(0, 0, RCIM_Cubic, 0, 0, Both, 0, 0.2f), Key(1, 1, RCIM_Cubic, 0, 0, Both, 0.3f));
        Assert.Equal(1f, curve.Eval(1f), Precision);
    }

    /// <summary>Close to where the cubic has a double root: the solver mustn't take it for one too early.</summary>
    [Theory]
    [InlineData(0.05f, 0.0127f)]
    [InlineData(0.1f, 0.08938f)]
    [InlineData(0.15f, 0.44278f)]
    [InlineData(0.17f, 0.52803f)]
    [InlineData(0.2f, 0.61337f)]
    [InlineData(0.3f, 0.77169f)]
    [InlineData(1f, 1f)]
    public void Engine_WeightedTangents_NearADoubleRoot(float time, float expected)
    {
        var curve = Curve(RCCE_Constant, RCCE_Constant, Key(0, 0, RCIM_Cubic, 0, 0, Both, 0, 0.3f), Key(1, 1, RCIM_Cubic, 0, 0, Both, 1.2f));
        Assert.Equal(expected, curve.Eval(time), Precision);
    }

    /// <summary>
    /// Two keys at the same time at the very start or end: up to 5.1 the curve's first and last key win at exactly that time, from 5.2 on the inner ones (5 and 10).
    /// Eval doesn't know the version and follows the older rule.
    /// </summary>
    [Theory]
    [InlineData(-1f, 0f)]
    [InlineData(0f, 0f)]
    [InlineData(0.5f, 7.5f)]
    [InlineData(1f, 20f)]
    public void Engine_TwoEdgeKeysAtTheSameTime(float time, float expected)
    {
        var curve = Curve(RCCE_Constant, RCCE_Constant, Key(0, 0), Key(0, 5), Key(1, 10), Key(1, 20));
        Assert.Equal(expected, curve.Eval(time), Precision);
    }

    /// <summary>
    /// Assets the user made in 4.27, one per fix: the editor draws them like this. CUE4Parse without our fixes gives 8.172, 0.312, 0.242, 0, 0.25 and 0.25.
    /// </summary>
    [Theory]
    [InlineData("CF_Tolerance", 0.565f, 2.858f)]
    [InlineData("CF_EaseInOut", 0.5f, 0.5f)]
    [InlineData("CF_ArriveOnly", 1f, 0.781f)]
    [InlineData("CF_Cycle", -0.75f, 0.75f)]
    [InlineData("CF_CycleOffset", 2.5f, 1.25f)]
    [InlineData("CF_Oscillate", 2f, 1f)]
    public void Editor_Samples(string asset, float time, float expected)
    {
        FRichCurveKey[] repeating = [Key(0, 0), Key(1, 1), Key(1.5f, 0.25f)];
        var curve = asset switch
        {
            "CF_Tolerance" => Curve(RCCE_Constant, RCCE_Constant, Key(0, 0, RCIM_Cubic, 0, 0, Both, 1, 1), Key(1, 10, RCIM_Cubic, 1, 1, Both, 1, 1)),
            "CF_EaseInOut" => Curve(RCCE_Constant, RCCE_Constant, Key(0, 0, RCIM_Cubic, 0, 0, Both, 0.5f, 0.5f), Key(1, 1, RCIM_Cubic, 0, 0, Both, 0.5f, 0.5f)),
            "CF_ArriveOnly" => Curve(RCCE_Constant, RCCE_Constant, Key(0, 0, RCIM_Cubic),
                Key(2, 1, RCIM_Cubic, -1, -1, ERichCurveTangentWeightMode.RCTWM_WeightedArrive, 1)),
            "CF_Cycle" => Curve(RCCE_Cycle, RCCE_Cycle, repeating),
            "CF_CycleOffset" => Curve(RCCE_CycleWithOffset, RCCE_CycleWithOffset, repeating),
            _ => Curve(RCCE_Oscillate, RCCE_Oscillate, repeating)
        };
        Assert.Equal(expected, curve.Eval(time), 0.001f);
    }

    [Theory]
    [InlineData(0.1f)]
    [InlineData(0.25f)]
    [InlineData(0.5f)]
    [InlineData(0.75f)]
    [InlineData(0.9f)]
    public void WeightedTangents_WithDefaultWeights_MatchUnweighted(float time)
    {
        // Flat tangents with weight = 1/3 of the key distance are the same bezier as the unweighted path.
        const float w = 1f / 3f;
        var unweighted = Curve(RCCE_Constant, RCCE_Constant, Key(0, 0, RCIM_Cubic), Key(1, 1, RCIM_Cubic));
        var weighted = Curve(RCCE_Constant, RCCE_Constant,
            Key(0, 0, RCIM_Cubic, weight: ERichCurveTangentWeightMode.RCTWM_WeightedBoth, arriveWeight: w, leaveWeight: w),
            Key(1, 1, RCIM_Cubic, weight: ERichCurveTangentWeightMode.RCTWM_WeightedBoth, arriveWeight: w, leaveWeight: w));

        Assert.Equal(unweighted.Eval(time), weighted.Eval(time), 2);
    }
}
