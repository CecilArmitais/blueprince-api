// BluePrinceAPI - FSM round-trip regression suite
//
// HOW TO RUN: paste through the Bridge `eval` op with the game running and focused.
// See tests/README.md. There is no compiled test host - these exercise a live game.
//
// ── WHY THIS FILE EXISTS IN THE REPO ──────────────────────────────────────────
//
// Until 2026-08-02 the "regression suite" was a set of scratchpad snippets that died
// with the session, so every pass re-derived its own checks and nothing accumulated.
// Everything below was written the day a specific bug escaped, and each check exists
// because that bug shipped.
//
// ── WHAT BYTE-IDENTITY DOES AND DOES NOT COVER ────────────────────────────────
//
// Byte-identity - export, import, re-export, compare - polices every field the format
// carries. That is most of them, and it is why the checks below do NOT re-verify
// maxLoopCount, showInInspector, the settings block or the enum/asset encodings: drop
// any of those in a refactor and R6 goes red on its own.
//
// It is blind to exactly three things, which is what R3-R5 are for:
//   - Unity message proxies, which live on the GameObject and are deliberately not in
//     the document. AddEventHandlerComponents() could regress and stay green forever.
//   - component.enabled, on any subject that happens to be enabled anyway.
//   - the template link, which is EXCLUDED from byte-identity by design.
//
// And one thing nothing here can catch: if the EXPORTER loses a field, the importer
// reads back the same wrong thing and every check agrees. That is how RawEnum survived
// six phases. The defence is a periodic audit of the object model against the format -
// see FSM-SUPPORT.md, "The fidelity audit" - not a test.
var sb = new System.Text.StringBuilder();
var flags = (Il2CppSystem.Reflection.BindingFlags)(4 | 16 | 32);
var failures = new System.Collections.Generic.List<string>();
var allT = Resources.FindObjectsOfTypeAll<Transform>();
var all = Resources.FindObjectsOfTypeAll<PlayMakerFSM>();

// HOST: the room-template holder itself, not a fixture room.
//
// It used to borrow `scratch_room`, which was wrong twice over: it tied the suite to a
// test room's continued existence, and `wipe(host)` destroys every PlayMaker component
// on the host - aimed at a real room that deletes that room's FSMs, and `example_room`
// now carries 11.
//
// The holder is the right host because it is guaranteed to exist (the API creates it),
// carries only a Transform - measured, so `wipe` is a no-op on it - and is INACTIVE,
// which is the documented-safe condition for building an FSM: nothing can start
// mid-import.
//
// Creating a throwaway child would read better, and is not available: this evaluator
// exposes neither `new GameObject(...)` (CS0143, no constructors defined) nor
// `GameObject.CreatePrimitive` (CS0117). `Instantiate` of an existing bare Transform
// does work, but needs a guaranteed-bare source, which would put a fixture dependency
// straight back in.
Transform host = null;
for (int i = 0; i < allT.Length && host == null; i++)
{
    var t = allT[i];
    if (t != null && t.parent == null && t.name == "BluePrinceAPI Room Templates") host = t;
}
if (host == null) { failures.Add("SETUP: 'BluePrinceAPI Room Templates' holder not found"); }

var listProxies = new System.Func<Transform, string>((Transform t) =>
{
    var s2 = "";
    var cs = t.GetComponents<Component>();
    for (int i = 0; i < cs.Length; i++)
    {
        if (cs[i] == null) continue;
        string n;
        try { n = cs[i].GetIl2CppType().Name; } catch (System.Exception) { continue; }
        if (n.IndexOf("PlayMaker") < 0 || n == "PlayMakerFSM") continue;
        if (s2.Length > 0) s2 += ", ";
        s2 += n;
    }
    return s2.Length == 0 ? "<none>" : s2;
});
var wipe = new System.Action<Transform>((Transform t) =>
{
    if (t == null) return;
    var cs = t.GetComponents<Component>();
    for (int i = 0; i < cs.Length; i++)
    {
        if (cs[i] == null) continue;
        string n;
        try { n = cs[i].GetIl2CppType().Name; } catch (System.Exception) { continue; }
        if (n.IndexOf("PlayMaker") >= 0) UnityEngine.Object.DestroyImmediate(cs[i]);
    }
});

Il2CppSystem.Type fty = null;
for (int i = 0; i < all.Length && fty == null; i++)
    if (all[i] != null && all[i].Fsm != null) fty = all[i].Fsm.GetIl2CppType();
var fEnter = fty.GetField("handleTriggerEnter", flags);

// ══ R1: nothing is unimplemented ═════════════════════════════════════════════
// Both populations. Parameters and VARIABLES go through different switches, and
// counting only parameters is what hid 661 unimportable FSMs.
var okVars = new System.Collections.Generic.List<string>();
okVars.Add("FsmInt"); okVars.Add("FsmFloat"); okVars.Add("FsmBool"); okVars.Add("FsmString");
okVars.Add("FsmVector2"); okVars.Add("FsmVector3"); okVars.Add("FsmColor");
okVars.Add("FsmQuaternion"); okVars.Add("FsmRect"); okVars.Add("FsmGameObject");
okVars.Add("FsmObject"); okVars.Add("FsmMaterial"); okVars.Add("FsmTexture");
okVars.Add("FsmEnum"); okVars.Add("FsmArray");
var badKinds = new System.Collections.Generic.List<string>();
badKinds.Add("Unknown"); badKinds.Add("FsmTemplateControl");
badKinds.Add("FunctionCall"); badKinds.Add("LayoutOption");

int blocked = 0, scanned = 0;
var sample = new System.Collections.Generic.List<PlayMakerFSM>();
PlayMakerFSM untemplatedTrigger = null, disabledSubject = null, templatedSubject = null;

for (int i = 0; i < all.Length; i++)
{
    var c = all[i];
    if (c == null) continue;
    HutongGames.PlayMaker.Fsm f = null;
    try { f = c.Fsm; } catch (System.Exception) { }
    if (f == null || f.States == null) continue;
    scanned++;

    bool bad = false;
    var vv = f.Variables == null ? null : f.Variables.GetAllNamedVariables();
    for (int v = 0; vv != null && v < vv.Length; v++)
    {
        if (vv[v] == null) continue;
        string tn;
        try { tn = vv[v].GetIl2CppType().Name; } catch (System.Exception) { continue; }
        if (!okVars.Contains(tn)) bad = true;
    }
    for (int s = 0; s < f.States.Length && !bad; s++)
    {
        var acts = f.States[s].Actions;
        for (int a = 0; acts != null && a < acts.Length && !bad; a++)
        {
            if (acts[a] == null) continue;
            BluePrinceAPI.FsmTools.FsmParam[] fl = null;
            try { fl = BluePrinceAPI.FsmTools.FsmReflect.Fields(acts[a]); } catch (System.Exception) { continue; }
            for (int fi = 0; fl != null && fi < fl.Length; fi++)
                if (badKinds.Contains(fl[fi].Kind.ToString())) bad = true;
        }
    }
    if (bad) blocked++;

    // subjects for R3-R5, each PINNED by the property under test rather than taken
    // first-come - a templated subject passes the proxy check without the fix present.
    bool small = f.States.Length > 0 && f.States.Length <= 20;
    FsmTemplate tpl = null;
    try { tpl = c.FsmTemplate; } catch (System.Exception) { }
    if (small)
    {
        bool trig = false;
        try { var o = fEnter.GetValue(f); if (o != null) trig = o.Unbox<bool>(); } catch (System.Exception) { }
        if (trig && tpl == null && untemplatedTrigger == null) untemplatedTrigger = c;
        if (tpl != null && templatedSubject == null) templatedSubject = c;
        bool en = true;
        try { en = c.enabled; } catch (System.Exception) { }
        if (!en && disabledSubject == null) disabledSubject = c;
    }
    if (scanned % 45 == 0 && f.States.Length > 0 && f.States.Length <= 22) sample.Add(c);
}

sb.Append("R1 unimplemented param kind or variable type: ");
sb.Append(blocked.ToString());
sb.Append(" of ");
sb.Append(scanned.ToString());
if (blocked != 0) { sb.Append("   FAIL"); failures.Add("R1: " + blocked.ToString() + " FSMs are unimportable"); }
else sb.Append("   PASS");

if (host != null)
{
    // ══ R2: broad sample, actually round-tripped ═════════════════════════════
    // The check that found dangling transitions when four censuses had not. A census
    // counts what you thought to count; this exercises the real path.
    int ok = 0, failed = 0, identical = 0;
    var reasons = new System.Collections.Generic.Dictionary<string, int>();
    for (int i = 0; i < sample.Count; i++)
    {
        wipe(host);
        string doc = null;
        try { doc = BluePrinceAPI.FsmTools.FsmExport.ToJson(sample[i]); }
        catch (System.Exception) { failed++; continue; }

        // FromJson is guarded too. It is DOCUMENTED to return a result carrying
        // Problems, so this used to call it bare - and an import that throws took the
        // whole suite with it, reporting nothing about the five checks that never ran.
        // A harness that cannot survive the failure it is looking for is not a harness.
        // Measured throw: ArgumentException converting GameObject to Camera.
        BluePrinceAPI.FsmTools.FsmImportResult res = null;
        string threw = null;
        try { res = BluePrinceAPI.FsmTools.FsmImport.FromJson(doc, host.gameObject); }
        catch (System.Exception ex) { threw = "THREW " + ex.GetType().Name + ": " + ex.Message; }

        if (threw != null)
        {
            failed++;
            var tr = threw.Length > 64 ? threw.Substring(0, 64) : threw;
            if (reasons.ContainsKey(tr)) reasons[tr]++; else reasons[tr] = 1;
            continue;
        }

        if (res.Ok)
        {
            ok++;
            if (BluePrinceAPI.FsmTools.FsmExport.ToJson(res.Component) == doc) identical++;
            UnityEngine.Object.DestroyImmediate(res.Component);
        }
        else
        {
            failed++;
            var r = res.Problems.Count > 0 ? res.Problems[0] : "unknown";
            if (r.Length > 64) r = r.Substring(0, 64);
            if (reasons.ContainsKey(r)) reasons[r]++; else reasons[r] = 1;
            if (res.Component != null) UnityEngine.Object.DestroyImmediate(res.Component);
        }
    }
    sb.Append("|R2 broad sample: ");
    sb.Append(ok.ToString()); sb.Append(" ok / ");
    sb.Append(failed.ToString()); sb.Append(" failed / ");
    sb.Append(identical.ToString()); sb.Append(" byte-identical  of ");
    sb.Append(sample.Count.ToString());
    // Baseline 2026-08-02: 245 ok, 10 failed, 217 identical of 255. Every failure is a
    // deliberate reference refusal - ambiguous asset names, or objects not present.
    if (sample.Count > 0 && (ok * 100) / sample.Count < 90)
    { sb.Append("   FAIL"); failures.Add("R2: import rate below 90%"); }
    else sb.Append("   PASS");
    foreach (var kv in reasons)
    { sb.Append("|      x"); sb.Append(kv.Value.ToString()); sb.Append("  "); sb.Append(kv.Key); }

    // ══ R3: message proxies - INVISIBLE to byte-identity ═════════════════════
    // The subject MUST be untemplated. SetFsmTemplate triggers an Init that wires
    // handlers, so a templated subject passes this whether or not the code works.
    sb.Append("||R3 proxies (untemplated subject): ");
    if (untemplatedTrigger == null) { sb.Append("NO SUBJECT - check skipped"); failures.Add("R3: no untemplated trigger subject"); }
    else
    {
        wipe(host);
        var doc = BluePrinceAPI.FsmTools.FsmExport.ToJson(untemplatedTrigger);
        var res = BluePrinceAPI.FsmTools.FsmImport.FromJson(doc, host.gameObject);
        sb.Append("'"); sb.Append(untemplatedTrigger.transform.name); sb.Append("'  ");
        if (!res.Ok) { sb.Append("import FAILED"); failures.Add("R3: import failed"); }
        else
        {
            var got = listProxies(host);
            int targets = -1;
            var hc = host.GetComponents<Component>();
            for (int i = 0; i < hc.Length; i++)
            {
                if (hc[i] == null) continue;
                string n;
                try { n = hc[i].GetIl2CppType().Name; } catch (System.Exception) { continue; }
                if (n.IndexOf("PlayMaker") < 0 || n == "PlayMakerFSM") continue;
                var pb = hc[i].GetIl2CppType().BaseType;
                var fT = pb == null ? null : pb.GetField("TargetFSMs", flags);
                if (fT == null) continue;
                try
                {
                    var boxed = fT.GetValue(hc[i]);
                    if (boxed == null) continue;
                    var o = boxed.GetIl2CppType().GetProperty("Count").GetValue(boxed);
                    if (o != null) targets = o.Unbox<int>();
                }
                catch (System.Exception) { }
            }
            sb.Append(got); sb.Append("  TargetFSMs="); sb.Append(targets.ToString());
            if (got == "<none>" || targets < 1)
            { sb.Append("   FAIL"); failures.Add("R3: imported trigger FSM has no wired proxy - it is DEAF"); }
            else sb.Append("   PASS");
            UnityEngine.Object.DestroyImmediate(res.Component);
        }
    }

    // ══ R4: component.enabled ════════════════════════════════════════════════
    sb.Append("|R4 enabled (disabled subject): ");
    if (disabledSubject == null) { sb.Append("NO SUBJECT - check skipped"); }
    else
    {
        wipe(host);
        var doc = BluePrinceAPI.FsmTools.FsmExport.ToJson(disabledSubject);
        var res = BluePrinceAPI.FsmTools.FsmImport.FromJson(doc, host.gameObject);
        if (!res.Ok) { sb.Append("import FAILED"); failures.Add("R4: import failed"); }
        else
        {
            sb.Append("'"); sb.Append(disabledSubject.transform.name);
            sb.Append("'  source=False imported=");
            sb.Append(res.Component.enabled.ToString());
            if (res.Component.enabled) { sb.Append("   FAIL"); failures.Add("R4: a disabled FSM imported as ENABLED"); }
            else sb.Append("   PASS");
            UnityEngine.Object.DestroyImmediate(res.Component);
        }
    }

    // ══ R5: the template link - EXCLUDED from byte-identity ══════════════════
    sb.Append("|R5 template link: ");
    if (templatedSubject == null) { sb.Append("NO SUBJECT - check skipped"); }
    else
    {
        wipe(host);
        string want = "?";
        try { want = templatedSubject.FsmTemplate.name; } catch (System.Exception) { }
        var doc = BluePrinceAPI.FsmTools.FsmExport.ToJson(templatedSubject);
        var res = BluePrinceAPI.FsmTools.FsmImport.FromJson(doc, host.gameObject);
        if (!res.Ok) { sb.Append("import FAILED"); failures.Add("R5: import failed"); }
        else
        {
            string got = "<null>";
            try { var t = res.Component.FsmTemplate; if (t != null) got = t.name; } catch (System.Exception) { }
            sb.Append("'"); sb.Append(want); sb.Append("' -> '"); sb.Append(got); sb.Append("'");
            if (got != want) { sb.Append("   FAIL"); failures.Add("R5: template not linked on import"); }
            else sb.Append("   PASS");
            UnityEngine.Object.DestroyImmediate(res.Component);
        }
    }

    // ══ R6: byte-identity control - polices everything IN the format ═════════
    sb.Append("|R6 CONTROL Nook rig byte-identity: ");
    PlayMakerFSM rig = null;
    for (int i = 0; i < all.Length && rig == null; i++)
    {
        var c = all[i];
        if (c == null || c.FsmName != "Go Items Random") continue;
        var rt = c.transform == null ? null : c.transform.root;
        if (rt != null && rt.name == "Nook") rig = c;
    }
    if (rig == null) { sb.Append("NOT FOUND"); failures.Add("R6: Nook rig missing"); }
    else
    {
        wipe(host);
        var doc = BluePrinceAPI.FsmTools.FsmExport.ToJson(rig);
        var res = BluePrinceAPI.FsmTools.FsmImport.FromJson(doc, host.gameObject);
        if (!res.Ok) { sb.Append("import FAILED"); failures.Add("R6: Nook rig import failed"); }
        else
        {
            bool same = BluePrinceAPI.FsmTools.FsmExport.ToJson(res.Component) == doc;
            sb.Append(same.ToString()); sb.Append("  ("); sb.Append(doc.Length.ToString()); sb.Append(" bytes)");
            if (!same) { sb.Append("   FAIL"); failures.Add("R6: Nook rig no longer round-trips"); }
            else sb.Append("   PASS");
            UnityEngine.Object.DestroyImmediate(res.Component);
        }
    }
    wipe(host);
}

sb.Append("||");
sb.Append(failures.Count == 0 ? "ALL CHECKS PASSED" : "FAILURES: " + failures.Count.ToString());
for (int i = 0; i < failures.Count; i++) { sb.Append("|   "); sb.Append(failures[i]); }
sb.ToString()
