# StreetsLite · 街区暴力优化

**SPT 4.1.6 ｜ EFT 40743 ｜ 客户端插件**

进街区先让瓶瓶罐罐下班。StreetsLite 用画面细节换流畅度，适合愿意牺牲画质、想让街区跑得轻松些的玩家。进街区自动生效，离开街区或关闭总开关后恢复。

默认会隐藏部分地面垃圾、植被和远景建筑，降低环境贴图精度，缩短高细节模型的显示距离，并减少阴影、反射和粒子特效。觉得画面太糊，可以在 **F12 → StreetsLite 街区优化** 里先把「贴图降级」调到 0。

### 可选联动

- **ORBIT** 已开启休眠时，街区的休眠距离上限为 150 米，普通唤醒为 120 米，敌对唤醒为 60 米，开镜唤醒为 300 米。远距离观察时可能看到 AI 较晚出现。联机时由主机控制 AI。
- **Visceral Combat** 将主动布娃娃触发距离限制在 15 米内，休眠等待最长 3 秒。

两项联动可在 F12 单独关闭。已有更低的数值会优先生效，原模组配置文件照旧。以上模组均为可选项，默认 AI 人数由你的刷怪配置决定。

### 安装与卸载

1. 在 GitHub Releases 的 Assets 中下载 `StreetsLite-0.4.0-SPT4.1.6.zip`，解压到 `EscapeFromTarkov.exe` 所在目录。
2. 确认插件位于 `BepInEx/plugins/StreetsLite.dll`，启动游戏即可。
3. 临时停用可在 F12 关闭「总开关」。彻底卸载请退出游戏后删除上述 DLL。

### Building from source

Use Windows, Visual Studio 2022 Community with the .NET desktop development workload, Python 3.13 and a local SPT 4.1.6 installation (EFT build 40743). If Visual Studio is installed elsewhere, set `$compiler` in `Build.ps1` to its Roslyn `csc.exe`.

Open PowerShell in the repository root. Replace the example path with the folder containing `EscapeFromTarkov.exe`.

```powershell
python -m pip install UnityPy==1.25.4
.\Build.ps1 -Game 'D:\SPT' -Reindex
```

The script indexes the installed Streets of Tarkov assets and embeds the resulting names in the plugin. The output is `build/StreetsLite.zip`. Subsequent builds can reuse the index by omitting `-Reindex`.
