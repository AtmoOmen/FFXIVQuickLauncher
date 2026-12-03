namespace XIVLauncher.Game.Exceptions;

public class GameExitedException
(
    int exitCode
) : Exception($"游戏过早退出，错误代码：{exitCode}");
