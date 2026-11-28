using System.IO;
using System.Reflection;
using System.Text;
using System.Text.Json;

namespace EarlyBird.App;

/// <summary>
/// 注入到网页里的外壳资源（样式 + 脚本）。
/// 以「独立文件 + 内嵌资源」的方式维护：改写样式/脚本不必碰 C# 字符串转义，
/// 发布后也不会以明文文件躺在程序目录里被顺手改坏。
/// </summary>
internal static class ShellAssets
{
    private const string CssResource = "EarlyBird.App.Shell.inject.css";
    private const string JsResource = "EarlyBird.App.Shell.inject.js";

    private static readonly string Css = ReadResource(CssResource, "inject.css");
    private static readonly string Js = ReadResource(JsResource, "inject.js");

    /// <summary>
    /// 一段在文档创建时（页面任何脚本之前）执行的脚本：
    /// 先挂样式表，再跑外壳逻辑。样式与逻辑都推迟到 DOMContentLoaded 生效，
    /// 次序由注册顺序决定 —— 样式一定先于「注入窗口按钮」的那个处理函数。
    /// </summary>
    public static string DocumentStartScript { get; } = Build();

    private static string Build()
    {
        var sb = new StringBuilder(64 * 1024);
        sb.Append("(function(){try{\n");
        sb.Append("var __ebCss=document.createElement('style');__ebCss.id='earlybird-shell';\n");
        sb.Append("__ebCss.textContent=").Append(JsonSerializer.Serialize(Css)).Append(";\n");
        sb.Append("var __ebPut=function(){(document.head||document.documentElement).appendChild(__ebCss);};\n");
        sb.Append("if(document.head){__ebPut();}else{document.addEventListener('DOMContentLoaded',__ebPut,{once:true});}\n");
        sb.Append(Js).Append('\n');
        sb.Append("}catch(e){console.error('[EarlyBird shell]',e);}})();");
        return sb.ToString();
    }

    private static string ReadResource(string exactName, string suffix)
    {
        var asm = Assembly.GetExecutingAssembly();
        var stream = asm.GetManifestResourceStream(exactName);
        if (stream is null)
        {
            // 兜底：不同 SDK/命名约定下资源名可能带前缀，按后缀再找一次
            foreach (var name in asm.GetManifestResourceNames())
            {
                if (!name.EndsWith(suffix, StringComparison.OrdinalIgnoreCase)) continue;
                stream = asm.GetManifestResourceStream(name);
                break;
            }
        }
        if (stream is null)
            throw new InvalidOperationException($"缺少内嵌资源 {exactName}（请检查 .csproj 的 EmbeddedResource 配置）");

        using (stream)
        using (var reader = new StreamReader(stream, Encoding.UTF8))
            return reader.ReadToEnd();
    }
}
