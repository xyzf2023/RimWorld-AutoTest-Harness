using System;
using System.Threading;
using System.Threading.Tasks;
using RimWorldAutoTestHarness.Controller.Bridge;

namespace RimWorldAutoTestHarness.Controller.Semantics
{
    internal static class SceneSemanticService
    {
        private const int MaxDesignationDimension = 100;

        public static async Task<JsonObject> DesignateAsync(
            IGameRuntime runtime,
            string designatorId,
            int x,
            int z,
            int width,
            int height,
            bool dryRun,
            CancellationToken cancellationToken)
        {
            if (string.IsNullOrWhiteSpace(designatorId))
            {
                throw new ArgumentException("--designator is required for scene-designate.");
            }

            if (width < 1 || height < 1 || width > MaxDesignationDimension || height > MaxDesignationDimension)
            {
                throw new ArgumentException(
                    "--width/--height must be between 1 and " + MaxDesignationDimension + ".");
            }

            await GameSemanticService.EnsureReadyAsync(runtime, cancellationToken);

            JsonValue applyValue;
            try
            {
                applyValue = await runtime.ApplyArchitectDesignatorAsync(
                    designatorId,
                    x,
                    z,
                    width,
                    height,
                    dryRun,
                    false,
                    cancellationToken);
            }
            catch (ToolCallFailedException ex)
            {
                throw new SemanticException(
                    SemanticErrorKind.DesignationRejected,
                    "apply_architect_designator rejected the request: " + ex.Message,
                    BuildRequestDetails(designatorId, x, z, width, height));
            }

            JsonObject result = SemanticJson.ResultObject(
                applyValue,
                "apply_architect_designator returned a non-object result.");

            int accepted = SemanticJson.GetInt(result, "acceptedCellCount") ?? 0;
            int rejected = SemanticJson.GetInt(result, "rejectedCellCount") ?? 0;
            JsonValue reasonsValue;
            JsonArray reasons = new JsonArray();
            if (result.TryGet("rejectedCells", out reasonsValue) && reasonsValue.IsArray)
            {
                reasons = reasonsValue.AsArray();
            }

            if (dryRun)
            {
                if (accepted < 1)
                {
                    JsonObject details = BuildRequestDetails(designatorId, x, z, width, height);
                    details.Add("accepted", accepted);
                    details.Add("rejected", rejected);
                    details.Add("reasons", reasons);
                    throw new SemanticException(
                        SemanticErrorKind.DesignationRejected,
                        "Dry-run rejected every requested cell.",
                        details);
                }

                JsonObject dryOutput = new JsonObject();
                dryOutput.Add("ok", true);
                dryOutput.Add("command", "scene.designate");
                dryOutput.Add("designator", designatorId);
                dryOutput.Add("cells", BuildCellsObject(x, z, width, height));
                dryOutput.Add("dryRun", true);
                dryOutput.Add("accepted", accepted);
                dryOutput.Add("rejected", rejected);
                dryOutput.Add("reasons", reasons);
                dryOutput.Add("mutated", false);
                return dryOutput;
            }

            if (accepted < 1)
            {
                JsonObject details = BuildRequestDetails(designatorId, x, z, width, height);
                details.Add("accepted", accepted);
                details.Add("rejected", rejected);
                details.Add("reasons", reasons);
                throw new SemanticException(
                    SemanticErrorKind.DesignationRejected,
                    "Designator accepted no cells.",
                    details);
            }

            bool verified = false;
            JsonArray verifiedCells = new JsonArray();
            for (int cz = z; cz < z + height && !verified; cz++)
            {
                for (int cx = x; cx < x + width && !verified; cx++)
                {
                    JsonObject cellResult = SemanticJson.ResultObject(
                        await runtime.GetCellInfoAsync(cx, cz, cancellationToken),
                        "get_cell_info returned a non-object result while verifying the designation.");
                    JsonObject cell = SemanticJson.GetObject(cellResult, "cell");
                    int? designationCount = SemanticJson.GetInt(cell, "designationCount");
                    JsonValue blueprintsValue;
                    int blueprintCount = 0;
                    if (cell != null && cell.TryGet("blueprintBuildDefs", out blueprintsValue) && blueprintsValue.IsArray)
                    {
                        blueprintCount = blueprintsValue.AsArray().Count;
                    }

                    if ((designationCount.HasValue && designationCount.Value > 0) || blueprintCount > 0)
                    {
                        verified = true;
                        verifiedCells.Add(SemanticJson.PositionObject(cx, cz));
                    }
                }
            }

            if (!verified)
            {
                JsonObject details = BuildRequestDetails(designatorId, x, z, width, height);
                details.Add("accepted", accepted);
                throw new SemanticException(
                    SemanticErrorKind.DesignationVerificationFailed,
                    "apply_architect_designator reported success but no designation/blueprint was found in the target cells.",
                    details);
            }

            JsonObject output = new JsonObject();
            output.Add("ok", true);
            output.Add("command", "scene.designate");
            output.Add("designator", designatorId);
            output.Add("cells", BuildCellsObject(x, z, width, height));
            output.Add("dryRun", false);
            output.Add("accepted", accepted);
            output.Add("rejected", rejected);
            output.Add("verified", true);
            output.Add("verifiedCells", verifiedCells);
            output.Add("verificationBasis", "designationCount/blueprintBuildDefs observed in target cells");
            return output;
        }

        private static JsonObject BuildCellsObject(int x, int z, int width, int height)
        {
            JsonObject cells = new JsonObject();
            cells.Add("x", x);
            cells.Add("z", z);
            cells.Add("width", width);
            cells.Add("height", height);
            return cells;
        }

        private static JsonObject BuildRequestDetails(
            string designatorId,
            int x,
            int z,
            int width,
            int height)
        {
            JsonObject details = new JsonObject();
            details.Add("designator", designatorId);
            details.Add("cells", BuildCellsObject(x, z, width, height));
            return details;
        }
    }
}
