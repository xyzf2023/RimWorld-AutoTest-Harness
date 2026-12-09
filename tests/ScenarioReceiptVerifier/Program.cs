using System;
using System.IO;
using RimWorldAutoTestHarness.Controller.Bridge;
using RimWorldAutoTestHarness.Controller.Semantics;

namespace RimWorldAutoTestHarness.Tests
{
    internal static class Program
    {
        // 通过生产判定函数读取固定输入。每次调用独立输出证据，供离线夹具核对。
        private static int Main(string[] args)
        {
            if (args.Length != 4) return 2;
            JsonObject input = JsonValue.Parse(File.ReadAllText(args[0])).AsObject();
            try
            {
                JsonObject save = ScenarioReceipt.VerifySaveReply(SemanticJson.GetObject(input, "saveReply"), args[1], args[2]);
                ScenarioReceipt.VerifyExpectedSave(save, args[1]);
                JsonObject load = ScenarioReceipt.VerifyLoadReply(SemanticJson.GetObject(input, "loadReply"), save, args[3]);
                JsonObject sample = ScenarioReceipt.VerifyCurrentGame(load, SemanticJson.GetObject(input, "finalGameInfo"));
                var result = new JsonObject();
                result.Add("verdict", "verified");
                result.Add("finalSample", sample);
                Console.WriteLine(result.ToJsonString());
                return 0;
            }
            catch (SemanticException error)
            {
                Console.WriteLine(error.Details.ToJsonString());
                return 1;
            }
        }
    }
}
