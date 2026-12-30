using System;
using System.Collections;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net;
using System.Security.Cryptography;
using System.Text;
using System.Threading;
using System.Web.Script.Serialization;

namespace ScreenLinkPC
{
    /// <summary>Mise à jour par la dernière version publiée sur GitHub : téléchargée, vérifiée, puis mise à la place de ce programme.</summary>
    static class Updater
    {
        public const string Page = "https://github.com/F5pbgLudovic/ScreenLink/releases/latest";
        const string Api = "https://api.github.com/repos/F5pbgLudovic/ScreenLink/releases/latest";
        const string Files = "https://github.com/F5pbgLudovic/ScreenLink/releases/download/";
        const string Exe = "ScreenLinkPC.exe";
        const string Local = "http://127.0.0.1:";

        static string server;          // essais : faux dépôt, sur ce PC seulement
        public static string Server { set { if (value != null && value.StartsWith(Local)) server = value; } }

        public sealed class Found { public string Version, Url, Sha; }

        public static bool Newer(string a, string b)
        {
            string[] x = a.Split('.'), y = b.Split('.');
            for (int i = 0; i < Math.Max(x.Length, y.Length); i++)
            {
                int p = 0, q = 0;
                if (i < x.Length) int.TryParse(x[i], out p);
                if (i < y.Length) int.TryParse(y[i], out q);
                if (p != q) return p > q;
            }
            return false;
        }

        static string S(Dictionary<string, object> d, string k) { object v; return d.TryGetValue(k, out v) ? v as string ?? "" : ""; }

        /// <summary>Lit la réponse de GitHub ; null si la version publiée n'est pas plus récente.</summary>
        static Found Parse(string json, string current, string files)
        {
            Dictionary<string, object> j = new JavaScriptSerializer { MaxJsonLength = 4000000 }.DeserializeObject(json) as Dictionary<string, object>;
            object list;
            if (j == null || !j.TryGetValue("assets", out list)) throw new Exception(L.T("Réponse de GitHub illisible.", "Unreadable answer from GitHub."));
            string tag = S(j, "tag_name").TrimStart('v', 'V');
            if (!Newer(tag, current)) return null;
            Dictionary<string, object> a = ((IEnumerable)list).OfType<Dictionary<string, object>>().FirstOrDefault(x => S(x, "name") == Exe);
            string h = a == null ? "" : S(a, "digest"), u = a == null ? "" : S(a, "browser_download_url");
            // sans empreinte, ou hors de la page des versions, rien n'est installé
            if (h.Length != 71 || !h.StartsWith("sha256:") || !u.StartsWith(files) || !u.EndsWith("/" + Exe))
                throw new Exception(L.T("La version " + tag + " existe, mais son fichier ne peut pas être vérifié.",
                                        "Version " + tag + " exists, but its file cannot be verified."));
            return new Found { Version = tag, Url = u, Sha = h.Substring(7).ToLowerInvariant() };
        }

        static HttpWebRequest Request(string url, string current)
        {
            ServicePointManager.SecurityProtocol |= SecurityProtocolType.Tls12;
            HttpWebRequest q = (HttpWebRequest)WebRequest.Create(url);
            q.UserAgent = "ScreenLink/" + current;
            q.Timeout = q.ReadWriteTimeout = 20000;
            if (url.StartsWith(Local)) q.Proxy = null;
            return q;
        }

        /// <summary>Version plus récente, ou null si celle-ci est la dernière.</summary>
        public static Found Look(string current)
        {
            try
            {
                HttpWebRequest q = Request(server ?? Api, current);
                q.Accept = "application/vnd.github+json";
                using (WebResponse r = q.GetResponse())
                using (StreamReader t = new StreamReader(r.GetResponseStream(), Encoding.UTF8))
                    return Parse(t.ReadToEnd(), current, server == null ? Files : Local);
            }
            catch (WebException e)
            {
                HttpWebResponse r = e.Response as HttpWebResponse;
                if (r != null && r.StatusCode == HttpStatusCode.NotFound) throw new Exception(L.T("Aucune version n'est publiée pour l'instant.", "No version is published yet."));
                throw new Exception(L.T("GitHub ne répond pas. Vérifiez l'accès à Internet.", "GitHub does not answer. Check the Internet connection."));
            }
        }

        static string Sha(string file)
        {
            using (SHA256 h = SHA256.Create())
            using (FileStream f = File.OpenRead(file))
                return BitConverter.ToString(h.ComputeHash(f)).Replace("-", "").ToLowerInvariant();
        }

        /// <summary>Remplace « exe » (le programme ouvert) par la version trouvée ; elle s'ouvre au prochain lancement.</summary>
        public static void Install(Found f, string current, string exe)
        {
            string next = exe + ".nouveau", old = exe + ".ancien";
            try { File.Create(next).Dispose(); }
            catch (Exception) { throw new Exception(L.T("Ce dossier est protégé : téléchargez la version " + f.Version + " sur la page de ScreenLink.", "This folder is protected: download version " + f.Version + " from the ScreenLink page.")); }
            try
            {
                try
                {
                    using (WebResponse r = Request(f.Url, current).GetResponse())
                    using (Stream src = r.GetResponseStream())
                    using (FileStream dst = File.Create(next))
                    {
                        byte[] b = new byte[65536];
                        long got = 0;
                        for (int n; (n = src.Read(b, 0, b.Length)) > 0; )
                        {
                            dst.Write(b, 0, n);
                            if ((got += n) > 50 * 1024 * 1024) throw new Exception(L.T("Fichier anormalement gros.", "Unexpectedly large file."));
                        }
                    }
                }
                catch (WebException) { throw new Exception(L.T("Le téléchargement a échoué.", "The download failed.")); }
                catch (IOException) { throw new Exception(L.T("Le téléchargement a échoué.", "The download failed.")); }
                if (Sha(next) != f.Sha) throw new Exception(L.T("Le fichier reçu n'est pas conforme. Rien n'a été installé.", "The downloaded file does not match. Nothing was installed."));
                if (File.Exists(old)) File.Delete(old);
                File.Move(exe, old);                  // Windows permet de renommer un programme ouvert
                try { File.Move(next, exe); }
                catch (Exception) { File.Move(old, exe); throw; }
                Log.W("Mise à jour : version " + f.Version + " en place");
            }
            finally { if (File.Exists(next)) File.Delete(next); }
        }

        /// <summary>Au démarrage : efface l'ancien programme laissé par la mise à jour (il peut finir de se fermer).</summary>
        public static void Clean(string exe)
        {
            string old = exe + ".ancien";
            for (int i = 0; i < 20 && File.Exists(old); i++)
                try { File.Delete(old); }
                catch (Exception) { Thread.Sleep(500); }
        }
    }
}
