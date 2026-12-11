// Обновления через GitHub Releases: узнать последнюю версию, скачать, проверить и подменить exe.
using System;
using System.Collections;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Net;
using System.Security.Cryptography;
using System.Text;
using System.Web.Script.Serialization;
using System.Windows.Forms;

static class Updater
{
    public const string Version = "1.001";
    public const string Repo = "Grubaka/GS.Download.Sorter";
    public const string RepoUrl = "https://github.com/" + Repo;
    const string AssetName = "GS.Download.Sorter.exe";

    public class Release
    {
        public string Tag, Notes, Page, Url, Sha256;
        public decimal Ver;
    }

    public static decimal Parse(string s)
    {
        if (s == null) return 0;
        s = s.Trim().TrimStart('v', 'V');
        decimal d;
        return decimal.TryParse(s, NumberStyles.Number, CultureInfo.InvariantCulture, out d) ? d : 0;
    }

    public static bool IsNewer(Release r) { return r != null && r.Url != null && r.Ver > Parse(Version); }

    static HttpWebRequest Request(string url)
    {
        ServicePointManager.SecurityProtocol |= SecurityProtocolType.Tls12;
        var req = (HttpWebRequest)WebRequest.Create(url);
        req.UserAgent = "GS.Download.Sorter/" + Version;
        req.Timeout = 20000;
        req.ReadWriteTimeout = 60000;
        return req;
    }

    static string GetText(string url)
    {
        var req = Request(url);
        req.Accept = "application/vnd.github+json";
        using (var resp = (HttpWebResponse)req.GetResponse())
        using (var sr = new StreamReader(resp.GetResponseStream(), Encoding.UTF8))
            return sr.ReadToEnd();
    }

    // Последний выпуск на GitHub или null, если выпусков ещё нет
    public static Release Latest()
    {
        string json;
        try { json = GetText("https://api.github.com/repos/" + Repo + "/releases/latest"); }
        catch (WebException ex)
        {
            var r = ex.Response as HttpWebResponse;
            if (r != null && r.StatusCode == HttpStatusCode.NotFound) return null;
            throw;
        }
        var d = new JavaScriptSerializer().DeserializeObject(json) as IDictionary;
        if (d == null) return null;
        var rel = new Release
        {
            Tag = Convert.ToString(d["tag_name"]),
            Notes = d.Contains("body") ? Convert.ToString(d["body"]) : "",
            Page = Convert.ToString(d["html_url"]),
        };
        rel.Ver = Parse(rel.Tag);
        string shaUrl = null;
        var assets = d["assets"] as object[];
        if (assets != null)
            foreach (var o in assets)
            {
                var a = o as IDictionary;
                if (a == null) continue;
                var name = Convert.ToString(a["name"]);
                if (name == AssetName)
                {
                    rel.Url = Convert.ToString(a["browser_download_url"]);
                    if (a.Contains("digest") && a["digest"] != null)
                    {
                        var dg = Convert.ToString(a["digest"]);
                        if (dg.StartsWith("sha256:")) rel.Sha256 = dg.Substring(7).ToLowerInvariant();
                    }
                }
                else if (name == AssetName + ".sha256") shaUrl = Convert.ToString(a["browser_download_url"]);
            }
        if (rel.Sha256 == null && shaUrl != null)
        {
            try { rel.Sha256 = GetText(shaUrl).Trim().Split(' ', '\t')[0].ToLowerInvariant(); } catch { }
        }
        return rel;
    }

    // Скачивает новую версию во временную папку и сверяет контрольную сумму
    public static string Download(Release r)
    {
        var tmp = Path.Combine(Path.GetTempPath(), "GS.Download.Sorter.update.exe");
        var req = Request(r.Url);
        using (var resp = req.GetResponse())
        using (var src = resp.GetResponseStream())
        using (var dst = File.Create(tmp))
            src.CopyTo(dst);
        string hash;
        using (var sha = SHA256.Create())
        using (var f = File.OpenRead(tmp))
            hash = BitConverter.ToString(sha.ComputeHash(f)).Replace("-", "").ToLowerInvariant();
        if (r.Sha256 == null || hash != r.Sha256)
        {
            File.Delete(tmp);
            throw new Exception("Скачанный файл не прошёл проверку контрольной суммы. Обновление отменено.");
        }
        return tmp;
    }

    // Можно ли записать новую версию поверх текущей
    public static bool CanWriteHere()
    {
        try
        {
            var probe = Path.Combine(Paths.AppDir, ".write-test");
            File.WriteAllText(probe, "1");
            File.Delete(probe);
            return true;
        }
        catch { return false; }
    }

    // Подменяет exe после выхода программы и запускает новую версию
    public static void ApplyAndRestart(string newExe)
    {
        string target = Application.ExecutablePath;
        int pid = Process.GetCurrentProcess().Id;
        Func<string, string> q = s => "'" + s.Replace("'", "''") + "'";
        string script =
            "try { Wait-Process -Id " + pid + " -Timeout 30 -ErrorAction SilentlyContinue } catch {}\n" +
            "for ($i = 0; $i -lt 40; $i++) { try { Copy-Item -LiteralPath " + q(newExe) + " -Destination " + q(target) + " -Force -ErrorAction Stop; break } catch { Start-Sleep -Milliseconds 500 } }\n" +
            "Remove-Item -LiteralPath " + q(newExe) + " -ErrorAction SilentlyContinue\n" +
            "Start-Process -FilePath " + q(target) + " -ArgumentList '--updated'\n";
        var enc = Convert.ToBase64String(Encoding.Unicode.GetBytes(script));
        var psi = new ProcessStartInfo(Paths.PowerShell, "-NoProfile -NonInteractive -ExecutionPolicy Bypass -WindowStyle Hidden -EncodedCommand " + enc);
        psi.UseShellExecute = false;
        psi.CreateNoWindow = true;
        Process.Start(psi);
    }
}
