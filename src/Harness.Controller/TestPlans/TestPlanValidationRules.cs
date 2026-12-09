using System.Text.RegularExpressions;

namespace RimWorldAutoTestHarness.Controller.TestPlans
{
    internal enum PlanAttrType
    {
        String,
        Bool,
        Int,
        ValueOrRef,
        BoolOrRef,
        IntOrRef,
        PawnOrRef,
        Result,
        ProbeRoot,
        LiteralOrRef,
        LiteralOrRefList,
        TypeLiteral,
        PathLiteral,
        PolicyLiteral
    }

    internal sealed class PlanAttrSpec
    {
        public PlanAttrType Type;
        public bool Required;

        public PlanAttrSpec(PlanAttrType type, bool required)
        {
            Type = type;
            Required = required;
        }
    }

    internal static class TestPlanValidationRules
    {
        internal static readonly Regex IdentifierPattern = new Regex(
            @"^[A-Za-z_][A-Za-z0-9_]*$",
            RegexOptions.Compiled);
        internal static readonly Regex VariablePattern = new Regex(
            @"^\$[A-Za-z_][A-Za-z0-9_]*(\.[A-Za-z_][A-Za-z0-9_]*)*$",
            RegexOptions.Compiled);
        internal static readonly Regex SegmentPattern = new Regex(
            @"^[A-Za-z_][A-Za-z0-9_]*$",
            RegexOptions.Compiled);
        internal static readonly Regex PolicyIdPattern = new Regex(
            @"^[A-Za-z0-9][A-Za-z0-9._-]{0,63}$",
            RegexOptions.Compiled);
        internal static readonly Regex TypeNamePattern = new Regex(
            @"^[A-Za-z_][A-Za-z0-9_]*(\.[A-Za-z_][A-Za-z0-9_]*)*$",
            RegexOptions.Compiled);
    }
}
