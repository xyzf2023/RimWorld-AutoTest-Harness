using System;

namespace RimWorldAutoTestHarness.Controller.TestPlans
{
    internal static class TestPlanStepValidation
    {
        internal static void ValidateFindPawn(
            TestPlanStepValidationContext context,
            TestStepModel step)
        {
            int selectors = 0;
            if (step.Attributes.ContainsKey("pawnId")) selectors++;
            if (step.Attributes.ContainsKey("name")) selectors++;
            if (step.Attributes.ContainsKey("first")) selectors++;
            if (step.Attributes.ContainsKey("pawnKindDefName")) selectors++;
            if (selectors > 1)
            {
                context.Error("<FindPawn> may use at most one selector among pawnId, name, first, or pawnKindDefName in TestCase '" + context.CaseId + "'.");
            }

            string kind;
            if (step.Attributes.TryGetValue("pawnKindDefName", out kind) && string.IsNullOrWhiteSpace(kind))
            {
                context.Error("<FindPawn pawnKindDefName> requires a non-empty exact PawnKindDef defName in TestCase '" + context.CaseId + "'.");
            }
        }

        internal static void ValidateMovePawn(
            TestPlanStepValidationContext context,
            TestStepModel step)
        {
            bool absolute = step.Attributes.ContainsKey("x") || step.Attributes.ContainsKey("z");
            bool offset = step.Attributes.ContainsKey("offsetX") || step.Attributes.ContainsKey("offsetZ");
            if (absolute && offset)
                context.Error("<MovePawn> cannot mix x/z with offsetX/offsetZ in TestCase '" + context.CaseId + "'.");
            else if (!absolute && !offset)
                context.Error("<MovePawn> requires x/z or offsetX/offsetZ in TestCase '" + context.CaseId + "'.");
            else if (absolute && (!step.Attributes.ContainsKey("x") || !step.Attributes.ContainsKey("z")))
                context.Error("<MovePawn> requires both x and z in TestCase '" + context.CaseId + "'.");
            else if (offset && (!step.Attributes.ContainsKey("offsetX") || !step.Attributes.ContainsKey("offsetZ")))
                context.Error("<MovePawn> requires both offsetX and offsetZ in TestCase '" + context.CaseId + "'.");
        }

        internal static void RequireExactlyOne(
            TestPlanStepValidationContext context,
            TestStepModel step,
            string first,
            string second)
        {
            if (step.Attributes.ContainsKey(first) == step.Attributes.ContainsKey(second))
                context.Error("<" + step.ElementName + "> requires exactly one of '" + first + "' or '" + second + "' in TestCase '" + context.CaseId + "'.");
        }

        internal static void RequireAtLeastOne(
            TestPlanStepValidationContext context,
            TestStepModel step,
            string first,
            string second)
        {
            if (!step.Attributes.ContainsKey(first) && !step.Attributes.ContainsKey(second))
                context.Error("<" + step.ElementName + "> requires at least one of " + first + "/" + second + " in TestCase '" + context.CaseId + "'.");
        }

        internal static void RequireNonBlankLabel(
            TestPlanStepValidationContext context,
            TestStepModel step)
        {
            string label;
            if (step.Attributes.TryGetValue("label", out label) && string.IsNullOrWhiteSpace(label))
                context.Error("<" + step.ElementName + "> requires a non-empty label in TestCase '" + context.CaseId + "'.");
        }

        internal static void ValidatePositiveLiteralIndex(
            TestPlanStepValidationContext context,
            TestStepModel step,
            string attribute)
        {
            string raw;
            long value;
            if (step.Attributes.TryGetValue(attribute, out raw) &&
                !raw.StartsWith("$", StringComparison.Ordinal) &&
                TestPlanValidator.TryParseInt(raw, out value) &&
                value <= 0)
            {
                context.Error("<" + step.ElementName + " " + attribute + "> must be 1-based and greater than zero in TestCase '" + context.CaseId + "'.");
            }
        }

        internal static void ValidateProbeShape(
            TestPlanStepValidationContext context,
            TestStepModel step)
        {
            string root;
            if (!step.Attributes.TryGetValue("root", out root)) return;
            bool pawn = step.Attributes.ContainsKey("pawn");
            bool thing = step.Attributes.ContainsKey("thing");
            bool type = step.Attributes.ContainsKey("type");
            string element = step.ElementName;

            if (root == "pawn")
            {
                Need(context, !pawn, element, "pawn");
                Ban(context, thing, element, "thing");
                Ban(context, type, element, "type");
            }
            else if (root == "thing")
            {
                Need(context, !thing, element, "thing");
                Ban(context, pawn, element, "pawn");
                Ban(context, type, element, "type");
            }
            else if (root == "comp")
            {
                Need(context, !thing, element, "thing");
                Need(context, !type, element, "type");
                Ban(context, pawn, element, "pawn");
            }
            else if (root == "game_component" || root == "world_component")
            {
                Need(context, !type, element, "type");
                Ban(context, pawn, element, "pawn");
                Ban(context, thing, element, "thing");
            }
        }

        internal static void ValidateWaitSettings(
            TestPlanStepValidationContext context,
            TestStepModel step)
        {
            long timeout;
            long poll;
            long watchdog;
            if (TryLiteral(step, "timeoutSeconds", out timeout) && (timeout < 1 || timeout > 3600))
                context.Error("<WaitUntil timeoutSeconds> must be 1..3600 in TestCase '" + context.CaseId + "'.");
            if (TryLiteral(step, "pollMilliseconds", out poll) && (poll < 50 || poll > 5000))
                context.Error("<WaitUntil pollMilliseconds> must be 50..5000 in TestCase '" + context.CaseId + "'.");
            if (TryLiteral(step, "tickWatchdogSeconds", out watchdog) && (watchdog < 1 || watchdog > 3600))
                context.Error("<WaitUntil tickWatchdogSeconds> must be 1..3600 in TestCase '" + context.CaseId + "'.");
            if (TryLiteral(step, "timeoutSeconds", out timeout) &&
                TryLiteral(step, "tickWatchdogSeconds", out watchdog) &&
                watchdog > timeout)
            {
                context.Error("tickWatchdogSeconds must not exceed timeoutSeconds in TestCase '" + context.CaseId + "'.");
            }
        }

        private static bool TryLiteral(TestStepModel step, string name, out long value)
        {
            string raw;
            if (!step.Attributes.TryGetValue(name, out raw) || raw.StartsWith("$", StringComparison.Ordinal))
            {
                value = 0;
                return false;
            }
            return TestPlanValidator.TryParseInt(raw, out value);
        }

        private static void Need(TestPlanStepValidationContext context, bool violated, string element, string attribute)
        {
            if (violated) context.Error("<" + element + "> requires '" + attribute + "' in TestCase '" + context.CaseId + "'.");
        }

        private static void Ban(TestPlanStepValidationContext context, bool violated, string element, string attribute)
        {
            if (violated) context.Error("<" + element + "> must not use '" + attribute + "' in TestCase '" + context.CaseId + "'.");
        }
    }
}
