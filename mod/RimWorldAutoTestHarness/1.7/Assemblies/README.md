# Assemblies output

`Harness.Core.csproj` 的 Debug/Release 输出目录均指向此处。

正常构建后应生成：

- `RimWorldAutoTestHarness.dll`
- 调试配置下可能同时生成 PDB

DLL/PDB 属于本机构建产物，已由 `.gitignore` 排除，不提交到仓库。
