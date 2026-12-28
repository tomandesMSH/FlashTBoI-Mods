// Run History: moves the runs the mod recorded from its Flash SharedObject (tfm_runhistory.sol) to a JSON file that
// the Isaac Run History web page imports: Documents\Isaac Run History\flash-runs.json.
//
// Used by "Run History.exe" and by the launcher of TBoI Flash Mods (which has a copy of this file).
//
// No run is lost or doubled:
//   - While the game runs, finished runs are only copied. Flash keeps the SharedObject in memory and writes it again,
//     so removing anything then would not last.
//   - The SharedObject is deleted only after the game has closed, after the JSON file has been written to the disk, read
//     back and found to contain every run, and only if it still has the content that was read. The mod makes a new one.
//   - Runs are told apart by their id. A run that is already in the JSON file isn't added again (a crash between
//     writing and deleting is harmless); if the two differ, the longer recording is kept.
//   - A JSON file that can't be read is never overwritten: it is put aside and the previous version (.bak) is used.
//   - Records that can't be read are kept: the SharedObject is copied next to the JSON file before it is deleted.
using System;
using System.Collections;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Text;
using System.Threading;
using System.Web.Script.Serialization;

static class RunHistory
{
    const string SolName = "tfm_runhistory.sol";
    const string ProjectorProcess = "flashplayer_32_sa";

    static readonly Dictionary<string, DateTime> copied = new Dictionary<string, DateTime>();

    public static string JsonPath()
    {
        return Path.Combine(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments), "Isaac Run History"),
                            "flash-runs.json");
    }

    static string SolRoot()
    {
        return Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),
                            Path.Combine("Macromedia", Path.Combine("Flash Player", "#SharedObjects")));
    }

    // Before the game starts and after it has closed: everything, also the run the game was closed in.
    public static bool Collect()
    {
        return Try(delegate { Sync(SolRoot(), JsonPath(), Process.GetProcessesByName(ProjectorProcess).Length == 0); });
    }

    // While the game runs: finished runs are copied when the SharedObject has changed.
    public static bool Copy()
    {
        return Try(delegate { Sync(SolRoot(), JsonPath(), false); });
    }

    static bool Try(ThreadStart action)
    {
        try
        {
            action();
            return true;
        }
        catch (Exception e)
        {
            // file being written or locked: the runs are still in the SharedObject and are tried again
            Log("not saved, will be tried again: " + e.Message);
            return false;
        }
    }

    // closed: no Flash Player is running, so the SharedObjects can be deleted
    public static void Sync(string solRoot, string jsonPath, bool closed)
    {
        if (!Directory.Exists(solRoot))
        {
            return;
        }
        using (Mutex mutex = new Mutex(false, "TFM_RunHistory"))
        {
            try
            {
                if (!mutex.WaitOne(15000))
                {
                    throw new IOException("another launcher is saving runs");
                }
            }
            catch (AbandonedMutexException)
            {
            }
            try
            {
                foreach (string dir in Directory.GetDirectories(solRoot))
                {
                    string sol = Path.Combine(Path.Combine(dir, "localhost"), SolName);
                    if (File.Exists(sol))
                    {
                        SyncFile(sol, jsonPath, closed);
                    }
                }
            }
            finally
            {
                mutex.ReleaseMutex();
            }
        }
    }

    static void SyncFile(string sol, string jsonPath, bool closed)
    {
        DateTime time = File.GetLastWriteTimeUtc(sol), last;
        if (!closed && copied.TryGetValue(sol, out last) && last == time)
        {
            return;
        }
        byte[] data = File.ReadAllBytes(sol);
        Dictionary<string, object> so = SharedObjectReader.Read(data);
        List<string> records = new List<string>();
        object v;
        if (so.TryGetValue("runs", out v) && v is List<object>)
        {
            foreach (object o in (List<object>)v)
            {
                records.Add(Convert.ToString(o, CultureInfo.InvariantCulture));
            }
        }
        if (closed && so.TryGetValue("cur", out v) && v is string)
        {
            records.Add((string)v);
        }
        // "id|seed|unlocks|chosen|daily", from games with the Seeds mod
        Dictionary<string, string> seeds = new Dictionary<string, string>();
        if (so.TryGetValue("seeds", out v) && v is List<object>)
        {
            foreach (object o in (List<object>)v)
            {
                string[] f = Convert.ToString(o, CultureInfo.InvariantCulture).Split('|');
                if (f.Length > 1 && f[1].Length == 8)
                {
                    seeds[f[0]] = f[1].Substring(0, 4) + " " + f[1].Substring(4);
                }
            }
        }
        List<Dictionary<string, object>> runs = new List<Dictionary<string, object>>();
        int unreadable = 0;
        foreach (string record in records)
        {
            try
            {
                Dictionary<string, object> run = RunRecord.Parse(record);
                string seed;
                if (seeds.TryGetValue(Id(run), out seed))
                {
                    run["seed"] = seed;
                }
                runs.Add(run);
            }
            catch (Exception)
            {
                unreadable++;
            }
        }
        object version;
        so.TryGetValue("mod", out version);
        if (runs.Count > 0)
        {
            Save(jsonPath, runs, version as string);
        }
        copied[sol] = time;
        if (!closed)
        {
            return;
        }
        if (unreadable > 0)
        {
            Directory.CreateDirectory(Path.GetDirectoryName(jsonPath));
            string copy = Path.Combine(Path.GetDirectoryName(jsonPath), "unreadable-" + Stamp() + ".sol");
            File.Copy(sol, copy, false);
            Log(unreadable + " record(s) can't be read, kept in " + copy);
        }
        if (Same(File.ReadAllBytes(sol), data))
        {
            File.Delete(sol);
        }
    }

    // Adds the runs to the JSON file. Returns only when they are safely in it; throws otherwise.
    static void Save(string path, List<Dictionary<string, object>> runs, string modVersion)
    {
        List<object> all = Load(path);
        Dictionary<string, int> index = new Dictionary<string, int>();
        for (int i = 0; i < all.Count; i++)
        {
            index[Id(all[i])] = i;
        }
        int added = 0, changed = 0;
        foreach (Dictionary<string, object> run in runs)
        {
            int at;
            if (!index.TryGetValue(Id(run), out at))
            {
                index[Id(run)] = all.Count;
                all.Add(run);
                added++;
            }
            else if (Frames(run) > Frames(all[at]))
            {
                all[at] = run;
                changed++;
            }
        }
        if (added + changed == 0)
        {
            return;
        }
        JavaScriptSerializer json = Json();
        StringBuilder s = new StringBuilder();
        s.Append("{\"format\":\"isaac-run-history\",\"version\":1,\"game\":\"flash\",\"modVersion\":");
        s.Append(json.Serialize(modVersion ?? ""));
        s.Append(",\"exportedAt\":\"").Append(RunRecord.Iso(DateTime.UtcNow)).Append("\",\"runs\":[");
        for (int i = 0; i < all.Count; i++)
        {
            s.Append(i > 0 ? ",\n" : "\n").Append(json.Serialize(all[i]));
        }
        s.Append("\n]}\n");

        Directory.CreateDirectory(Path.GetDirectoryName(path));
        string tmp = path + ".tmp";
        using (FileStream f = new FileStream(tmp, FileMode.Create, FileAccess.Write, FileShare.None))
        {
            byte[] bytes = new UTF8Encoding(false).GetBytes(s.ToString());
            f.Write(bytes, 0, bytes.Length);
            f.Flush(true);
        }
        Dictionary<string, bool> written = new Dictionary<string, bool>();
        foreach (object run in Read(tmp))
        {
            written[Id(run)] = true;
        }
        foreach (object run in all)
        {
            if (!written.ContainsKey(Id(run)))
            {
                throw new IOException("run " + Id(run) + " is missing in the written file");
            }
        }
        if (File.Exists(path))
        {
            File.Replace(tmp, path, path + ".bak");
        }
        else
        {
            File.Move(tmp, path);
        }
        Log("saved " + added + " new run(s)" + (changed > 0 ? ", completed " + changed : "") + "; " + all.Count + " in total");
    }

    static List<object> Load(string path)
    {
        if (File.Exists(path))
        {
            string text = File.ReadAllText(path); // a locked file is an IOException, not a damaged one
            try
            {
                return Runs(text);
            }
            catch (Exception e)
            {
                string aside = Path.Combine(Path.GetDirectoryName(path), "flash-runs.damaged-" + Stamp() + ".json");
                File.Move(path, aside);
                Log("flash-runs.json can't be read (" + e.Message + "), kept as " + aside);
            }
        }
        string bak = path + ".bak";
        if (File.Exists(bak))
        {
            string text = File.ReadAllText(bak);
            try
            {
                return Runs(text);
            }
            catch (Exception e)
            {
                string aside = Path.Combine(Path.GetDirectoryName(path), "flash-runs.damaged-" + Stamp() + ".bak.json");
                File.Move(bak, aside);
                Log("flash-runs.json.bak can't be read (" + e.Message + "), kept as " + aside);
            }
        }
        return new List<object>();
    }

    static List<object> Read(string path)
    {
        return Runs(File.ReadAllText(path));
    }

    static List<object> Runs(string text)
    {
        Dictionary<string, object> root = Json().DeserializeObject(text) as Dictionary<string, object>;
        object runs;
        if (root == null || !root.TryGetValue("runs", out runs) || !(runs is IEnumerable))
        {
            throw new InvalidDataException("not a run history");
        }
        List<object> result = new List<object>();
        foreach (object run in (IEnumerable)runs)
        {
            Id(run);
            result.Add(run);
        }
        return result;
    }

    static JavaScriptSerializer Json()
    {
        JavaScriptSerializer json = new JavaScriptSerializer();
        json.MaxJsonLength = int.MaxValue;
        return json;
    }

    static string Id(object run)
    {
        return (string)((Dictionary<string, object>)run)["id"];
    }

    static long Frames(object run)
    {
        object n;
        return ((Dictionary<string, object>)run).TryGetValue("durationFrames", out n) ? Convert.ToInt64(n) : 0;
    }

    static bool Same(byte[] a, byte[] b)
    {
        if (a.Length != b.Length)
        {
            return false;
        }
        for (int i = 0; i < a.Length; i++)
        {
            if (a[i] != b[i])
            {
                return false;
            }
        }
        return true;
    }

    static string Stamp()
    {
        return DateTime.Now.ToString("yyyyMMdd-HHmmssfff", CultureInfo.InvariantCulture);
    }

    // run-history.log next to the launcher (kept short)
    static void Log(string line)
    {
        try
        {
            string path = Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "run-history.log");
            if (File.Exists(path) && new FileInfo(path).Length > 100000)
            {
                File.Delete(path);
            }
            File.AppendAllText(path, DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss") + "  " + line + Environment.NewLine);
        }
        catch (Exception)
        {
        }
    }
}

// One run as the mod writes it (as2/rhist_record.as) -> the run format of the web page (run-history.schema.json).
static class RunRecord
{
    static readonly string[] Characters = { "Isaac", "Magdalene", "Cain", "Judas", "???", "Eve", "Samson" };

    // boss id (the game's _root.bosss) -> name and the enemy types of that boss
    static readonly string[] Bosses = {
        null, "Monstro:20", "Larry Jr.:19", "Chub:28", "Gurdy:36", "Monstro II:43", "Mom:45", "Scolex:62", "Mom's Heart:78",
        "Famine:63", "Pestilence:64", "War:65", "Death:66", "The Duke of Flies:67", "Peep:68", "Loki:69", "Blastocyst:74,75,76",
        "Gemini:79", "Fistula:71,72,73", "Gish:43", "Steven:79", "C.H.A.D.:28", "The Headless Horseman:82,83", "The Fallen:81",
        "Satan:84", "It Lives:78", "The Hollow:19", "The Carrion Queen:28", "Gurdy Jr.:99", "The Husk:67", "The Bloat:68",
        "Lokii:69", "The Blighted Ovum:79", "Teratoma:71,72,73", "Widow:100", "Mask of Infamy:97,98", "The Wretched:100",
        "Pin:62", "Conquest:65", "Isaac:102", "???:102", "Daddy Long Legs:101", "Triachnid:101" };

    public static Dictionary<string, object> Parse(string record)
    {
        string[] f = record.Split('|');
        if (f.Length != 16 || f[0] != "1" || f[1] == "")
        {
            throw new FormatException("unknown record");
        }
        Dictionary<string, object> run = new Dictionary<string, object>();
        run["id"] = f[1];
        run["game"] = "flash";
        run["startedAt"] = Iso(Epoch.AddSeconds(Int(f[2])));
        run["endedAt"] = Iso(Epoch.AddSeconds(Int(f[3])));
        run["durationFrames"] = Int(f[4]);
        int who = Int(f[5]);
        run["character"] = Pair("id", who, "name", who >= 0 && who < Characters.Length ? Characters[who] : "?");
        run["difficulty"] = f[6] == "1" ? "hard" : "normal";
        if (Int(f[7]) > 0)
        {
            Dictionary<string, object> challenge = new Dictionary<string, object>();
            challenge["id"] = Int(f[7]);
            run["challenge"] = challenge;
        }

        List<object> floors = new List<object>();
        foreach (string floor in List(f[12]))
        {
            string[] p = floor.Split(':');
            Dictionary<string, object> o = Pair("stage", Int(p[0]), "stageType", Int(p[1]));
            o["curses"] = Int(p[2]);
            o["enteredAtFrame"] = Int(p[3]);
            List<object> bosses = new List<object>();
            foreach (string boss in p[4].Split(new char[] { ',' }, StringSplitOptions.RemoveEmptyEntries))
            {
                string[] b = boss.Split('@');
                bosses.Add(Pair("bossId", Int(b[0]), "frame", Int(b[1])));
            }
            o["bosses"] = bosses;
            if (p[5] != "")
            {
                o["stats"] = Stats(p[5]);
            }
            floors.Add(o);
        }
        run["floors"] = floors;

        Dictionary<string, object> result = new Dictionary<string, object>();
        result["type"] = f[8] == "w" ? "win" : f[8] == "d" ? "death" : f[8] == "q" ? "quit" : Fail();
        if (f[9] != "")
        {
            result["ending"] = Ending(Int(f[9]));
        }
        if (f[10] != "")
        {
            result["killedBy"] = Killer(Int(f[10]), f[11] == "" ? 0 : Int(f[11]));
        }
        if (floors.Count > 0)
        {
            Dictionary<string, object> last = (Dictionary<string, object>)floors[floors.Count - 1];
            result["stage"] = last["stage"];
            result["stageType"] = last["stageType"];
        }
        run["result"] = result;
        run["items"] = Pickups(f[13]);
        run["trinkets"] = Pickups(f[14]);
        if (f[15] != "")
        {
            run["stats"] = Stats(f[15]);
        }
        return run;
    }

    // frame of the game's root timeline the ending started on
    static string Ending(int frame)
    {
        return frame == 9 ? "MOM" : frame == 22 ? "SATAN" : frame == 23 ? "ISAAC" : frame == 24 ? "BLUE_BABY" : "MOMS_HEART";
    }

    static Dictionary<string, object> Killer(int type, int bossId)
    {
        Dictionary<string, object> killer = new Dictionary<string, object>();
        killer["type"] = type;
        if (bossId > 0 && bossId < Bosses.Length)
        {
            int colon = Bosses[bossId].LastIndexOf(':');
            if (Array.IndexOf(Bosses[bossId].Substring(colon + 1).Split(','), type.ToString(CultureInfo.InvariantCulture)) >= 0)
            {
                killer["name"] = Bosses[bossId].Substring(0, colon);
                killer["boss"] = true;
                killer["bossId"] = bossId;
            }
        }
        return killer;
    }

    static List<object> Pickups(string text)
    {
        List<object> result = new List<object>();
        foreach (string item in List(text))
        {
            string[] p = item.Split(':');
            Dictionary<string, object> o = Pair("id", Int(p[0]), "floor", Int(p[1]));
            o["frame"] = Int(p[2]);
            o["roomType"] = Int(p[3]);
            if (p[4] == "1")
            {
                o["starting"] = true;
            }
            result.Add(o);
        }
        return result;
    }

    static Dictionary<string, object> Stats(string text)
    {
        string[] names = { "damage", "tears", "speed", "range", "shotSpeed", "luck" };
        string[] p = text.Split(',');
        Dictionary<string, object> o = new Dictionary<string, object>();
        for (int i = 0; i < names.Length; i++)
        {
            o[names[i]] = Int(p[i]) / 100m;
        }
        return o;
    }

    static readonly DateTime Epoch = new DateTime(1970, 1, 1, 0, 0, 0, DateTimeKind.Utc);

    public static string Iso(DateTime t)
    {
        return t.ToString("yyyy-MM-dd'T'HH:mm:ss'Z'", CultureInfo.InvariantCulture);
    }

    static string[] List(string text)
    {
        return text.Split(new char[] { ';' }, StringSplitOptions.RemoveEmptyEntries);
    }

    static int Int(string s)
    {
        return int.Parse(s, NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture);
    }

    static string Fail()
    {
        throw new FormatException("unknown result");
    }

    static Dictionary<string, object> Pair(string a, object x, string b, object y)
    {
        Dictionary<string, object> o = new Dictionary<string, object>();
        o[a] = x;
        o[b] = y;
        return o;
    }
}

// Reads a Flash SharedObject file (AMF0): strings, numbers, booleans, arrays (List) and objects (Dictionary).
class SharedObjectReader
{
    readonly byte[] d;
    int p;

    SharedObjectReader(byte[] d)
    {
        this.d = d;
    }

    public static Dictionary<string, object> Read(byte[] data)
    {
        if (data.Length < 18 || Encoding.ASCII.GetString(data, 6, 4) != "TCSO")
        {
            throw new InvalidDataException("not a SharedObject");
        }
        SharedObjectReader r = new SharedObjectReader(data);
        r.p = 2;
        if (r.U32() != data.Length - 6)
        {
            throw new InvalidDataException("incomplete SharedObject");
        }
        r.p = 16;
        r.Str(r.U16());
        r.p += 4; // AMF version
        Dictionary<string, object> result = new Dictionary<string, object>();
        while (r.p < data.Length)
        {
            string key = r.Str(r.U16());
            result[key] = r.Value();
            r.p++; // trailing 0
        }
        return result;
    }

    int U16()
    {
        p += 2;
        return (d[p - 2] << 8) | d[p - 1];
    }

    int U32()
    {
        p += 4;
        return (d[p - 4] << 24) | (d[p - 3] << 16) | (d[p - 2] << 8) | d[p - 1];
    }

    string Str(int n)
    {
        p += n;
        return Encoding.UTF8.GetString(d, p - n, n);
    }

    object Value()
    {
        int t = d[p++];
        switch (t)
        {
            case 0:
                byte[] b = new byte[8];
                for (int i = 0; i < 8; i++)
                {
                    b[7 - i] = d[p + i];
                }
                p += 8;
                return BitConverter.ToDouble(b, 0);
            case 1: return d[p++] != 0;
            case 2: return Str(U16());
            case 12: return Str(U32());
            case 3: return Object();
            case 5: case 6: return null;
            case 8:
                p += 4;
                SortedDictionary<int, object> sorted = new SortedDictionary<int, object>();
                foreach (KeyValuePair<string, object> e in Object())
                {
                    int i;
                    if (int.TryParse(e.Key, out i))
                    {
                        sorted[i] = e.Value;
                    }
                }
                return new List<object>(sorted.Values);
            case 10:
                List<object> list = new List<object>();
                for (int n = U32(); n > 0; n--)
                {
                    list.Add(Value());
                }
                return list;
            default: throw new InvalidDataException("AMF0 type " + t);
        }
    }

    Dictionary<string, object> Object()
    {
        Dictionary<string, object> o = new Dictionary<string, object>();
        while (true)
        {
            string k = Str(U16());
            if (k == "" && d[p] == 9)
            {
                p++;
                return o;
            }
            o[k] = Value();
        }
    }
}
