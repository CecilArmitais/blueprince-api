using HutongGames.PlayMaker;
using UnityEngine;

namespace BluePrinceAPI
{
    /// <summary>
    /// Phase 5: an FSM as JSON, in a form an importer can rebuild from.
    ///
    /// ── REVERSIBILITY BEATS READABILITY WHERE THEY CONFLICT ───────────────
    ///
    /// Three things this format refuses to collapse, each because collapsing it
    /// produces a file that imports cleanly and is quietly wrong:
    ///
    ///   LITERAL vs VARIABLE. A parameter with a non-empty NamedVariable.Name is a
    ///   REFERENCE to an FSM variable, not the value it currently holds. Measured:
    ///   23745 of 121564 single wrappers are bound - one in five. Writing the
    ///   current value would freeze a fifth of every FSM's dynamic behaviour while
    ///   looking perfectly correct.
    ///
    ///   OBJECT IDENTITY. See FsmRef: 43% of GameObject references point at prefab
    ///   ASSETS rather than scene objects, so the scheme prefix is part of the data.
    ///
    ///   UNRECOGNISED FIELDS. Anything the taxonomy cannot classify is emitted with
    ///   an explicit "unsupported" marker rather than skipped. A missing field is
    ///   indistinguishable from a field that was never there, which is how an
    ///   exporter loses behaviour silently.
    ///
    /// Nested wrappers are real and are handled: FsmEventTarget contains an
    /// FsmOwnerDefault and a PlayMakerFSM, so parameters are not uniformly flat.
    /// </summary>
    public static class FsmExport
    {
        public const int SchemaVersion = 1;

        /// <summary>Export an FSM component, using its GameObject as the path root.</summary>
        public static string ToJson(PlayMakerFSM component, bool pretty = true)
            => component == null
                ? null
                : ToJson(component.Fsm, component.transform, pretty);

        /// <summary>
        /// Export an FSM. <paramref name="owner"/> is the transform relative paths
        /// are measured from; pass null and every scene reference becomes absolute.
        /// </summary>
        public static string ToJson(Fsm fsm, Transform owner, bool pretty = true)
        {
            if (fsm == null) return null;

            var j = new Json(pretty);
            j.Obj();
            j.Num("schema", SchemaVersion);
            j.Str("name", fsm.name);
            j.Str("startState", fsm.StartState);
            j.Str("description", fsm.description);

            WriteEvents(j, fsm);
            WriteVariables(j, fsm, owner);
            WriteTransitions(j, "globalTransitions", fsm.GlobalTransitions);
            WriteStates(j, fsm, owner);

            j.EndObj();
            return j.ToString();
        }

        // ── events ───────────────────────────────────────────────────────────

        private static void WriteEvents(Json j, Fsm fsm)
        {
            j.Arr("events");
            var events = fsm.Events;
            if (events != null)
                for (var i = 0; i < events.Length; i++)
                {
                    var e = events[i];
                    if (e == null) continue;
                    j.Obj();
                    j.Str("name", e.Name);
                    j.Bool("global", e.IsGlobal);
                    j.EndObj();
                }
            j.EndArr();
        }

        // ── variables ────────────────────────────────────────────────────────

        private static void WriteVariables(Json j, Fsm fsm, Transform owner)
        {
            j.Arr("variables");
            var vars = fsm.Variables;
            var all = vars?.GetAllNamedVariables();
            if (all != null)
                for (var i = 0; i < all.Length; i++)
                {
                    var v = all[i];
                    if (v == null) continue;
                    j.Obj();
                    j.Str("name", v.Name);
                    j.Str("type", v.GetIl2CppType().Name);
                    WriteNamedValue(j, "value", v, owner);
                    j.EndObj();
                }
            j.EndArr();
        }

        // ── states / actions ─────────────────────────────────────────────────

        private static void WriteStates(Json j, Fsm fsm, Transform owner)
        {
            j.Arr("states");
            var states = fsm.States;
            if (states != null)
                for (var i = 0; i < states.Length; i++)
                {
                    var s = states[i];
                    if (s == null) continue;
                    j.Obj();
                    j.Str("name", s.Name);
                    j.Str("description", s.Description);
                    j.Bool("isSequence", s.IsSequence);
                    WriteTransitions(j, "transitions", s.Transitions);

                    j.Arr("actions");
                    var actions = s.Actions;
                    if (actions != null)
                        for (var a = 0; a < actions.Length; a++)
                            WriteAction(j, actions[a], owner);
                    j.EndArr();

                    j.EndObj();
                }
            j.EndArr();
        }

        private static void WriteTransitions(Json j, string name,
            Il2CppInterop.Runtime.InteropTypes.Arrays.Il2CppReferenceArray<FsmTransition> transitions)
        {
            j.Arr(name);
            if (transitions != null)
                for (var i = 0; i < transitions.Length; i++)
                {
                    var t = transitions[i];
                    if (t == null) continue;
                    j.Obj();
                    j.Str("event", t.EventName);
                    j.Str("toState", t.ToState);
                    j.EndObj();
                }
            j.EndArr();
        }

        private static void WriteAction(Json j, FsmStateAction action, Transform owner)
        {
            if (action == null) return;
            j.Obj();
            j.Str("type", action.GetIl2CppType().FullName);
            j.Bool("enabled", action.Enabled);

            j.Obj("params");
            var fields = FsmReflect.Fields(action);
            for (var i = 0; i < fields.Length; i++)
                WriteParam(j, action, fields[i], owner);
            j.EndObj();

            j.EndObj();
        }

        // ── one parameter ────────────────────────────────────────────────────

        private static void WriteParam(Json j, Il2CppSystem.Object holder, FsmParam p, Transform owner)
        {
            var raw = FsmReflect.ReadRaw(holder, p);

            j.Obj(p.Name);
            j.Str("kind", p.Kind.ToString());
            if (p.IsArray) j.Bool("array", true);

            // ABSENT means the wrapper OBJECT is missing, which is a different thing
            // from a wrapper holding null. A distinct key rather than "value": null,
            // because for FsmString those two states would otherwise be written
            // identically - Json.Str emits bare null for a null string. Neither state
            // occurs for strings in this game today, but a format that cannot express
            // a distinction cannot round-trip it either, and the exporter is the wrong
            // place to be approximately right.
            if (raw == null) { j.Bool("absent", true); j.EndObj(); return; }

            if (p.IsArray)
            {
                var arr = raw.TryCast<Il2CppSystem.Array>();
                j.Arr("items");
                if (arr != null)
                    for (var i = 0; i < arr.Length; i++)
                    {
                        var element = arr.GetValue(i);
                        j.Obj();
                        WriteWrapperBody(j, element, p.Kind, owner);
                        j.EndObj();
                    }
                j.EndArr();
                j.EndObj();
                return;
            }

            WriteWrapperBody(j, raw, p.Kind, owner);
            j.EndObj();
        }

        /// <summary>
        /// The body of one value: literal, variable reference, object reference, or
        /// a decoded composite.
        /// </summary>
        private static void WriteWrapperBody(Json j, Il2CppSystem.Object value,
                                             FsmParamKind kind, Transform owner)
        {
            if (value == null) { j.Bool("absent", true); return; }

            // A bound NamedVariable is a REFERENCE. Emitting its current value here
            // is the single most damaging thing this exporter could do, so the check
            // comes before anything that would read one.
            var named = value.TryCast<NamedVariable>();
            if (named != null && !string.IsNullOrEmpty(named.Name))
            {
                j.Str("var", named.Name);
                return;
            }

            switch (kind)
            {
                case FsmParamKind.FsmInt:    j.Num("value", value.Cast<FsmInt>().Value);    return;
                case FsmParamKind.FsmFloat:  j.Num("value", value.Cast<FsmFloat>().Value);  return;
                case FsmParamKind.FsmBool:   j.Bool("value", value.Cast<FsmBool>().Value);  return;
                case FsmParamKind.FsmString: j.Str("value", value.Cast<FsmString>().Value); return;

                case FsmParamKind.FsmVector2:
                {
                    var v = value.Cast<FsmVector2>().Value;
                    j.Num("x", v.x); j.Num("y", v.y); return;
                }
                case FsmParamKind.FsmVector3:
                {
                    var v = value.Cast<FsmVector3>().Value;
                    j.Num("x", v.x); j.Num("y", v.y); j.Num("z", v.z); return;
                }
                case FsmParamKind.FsmColor:
                {
                    var c = value.Cast<FsmColor>().Value;
                    j.Num("r", c.r); j.Num("g", c.g); j.Num("b", c.b); j.Num("a", c.a); return;
                }
                case FsmParamKind.FsmQuaternion:
                {
                    var q = value.Cast<FsmQuaternion>().Value;
                    j.Num("x", q.x); j.Num("y", q.y); j.Num("z", q.z); j.Num("w", q.w); return;
                }
                case FsmParamKind.FsmRect:
                {
                    var r = value.Cast<FsmRect>().Value;
                    j.Num("x", r.x); j.Num("y", r.y); j.Num("w", r.width); j.Num("h", r.height); return;
                }
                case FsmParamKind.FsmEnum:
                {
                    var e = value.Cast<FsmEnum>();
                    j.Str("enumType", e.EnumType?.FullName);
                    j.Str("value", e.Value == null ? null : e.Value.ToString());
                    return;
                }

                case FsmParamKind.FsmGameObject:
                    Ref(j, FsmRef.Encode(value.Cast<FsmGameObject>().Value, owner)); return;
                case FsmParamKind.FsmObject:
                    Ref(j, FsmRef.Encode(value.Cast<FsmObject>().Value, owner)); return;
                case FsmParamKind.FsmMaterial:
                    Ref(j, FsmRef.Encode(value.Cast<FsmMaterial>().Value, owner)); return;
                case FsmParamKind.FsmTexture:
                    Ref(j, FsmRef.Encode(value.Cast<FsmTexture>().Value, owner)); return;
                case FsmParamKind.RawUnityObject:
                    Ref(j, FsmRef.Encode(value.TryCast<Object>(), owner)); return;

                case FsmParamKind.FsmEvent:
                    j.Str("event", value.Cast<FsmEvent>().Name); return;

                // ── composites, decoded rather than blobbed ──────────────────
                // FsmOwnerDefault and FsmEventTarget are 4303+ fields between them
                // and are flat structs of wrappers; treating them as opaque would
                // lose every SendEvent target in the game.
                case FsmParamKind.FsmOwnerDefault:
                {
                    var o = value.Cast<FsmOwnerDefault>();
                    j.Str("ownerOption", o.OwnerOption.ToString());
                    if (o.GameObject != null && !string.IsNullOrEmpty(o.GameObject.Name))
                        j.Str("var", o.GameObject.Name);
                    else
                        Ref(j, FsmRef.Encode(o.GameObject?.Value, owner));
                    return;
                }
                case FsmParamKind.FsmEventTarget:
                {
                    var t = value.Cast<FsmEventTarget>();
                    j.Str("target", t.target.ToString());
                    j.Bool("excludeSelf", t.excludeSelf != null && t.excludeSelf.Value);
                    j.Bool("sendToChildren", t.sendToChildren != null && t.sendToChildren.Value);
                    j.Str("fsmName", t.fsmName?.Value);
                    if (t.gameObject != null)
                    {
                        j.Obj("gameObject");
                        WriteWrapperBody(j, t.gameObject, FsmParamKind.FsmOwnerDefault, owner);
                        j.EndObj();
                    }
                    else j.Null("gameObject");
                    j.Str("fsmComponent", FsmRef.EncodeComponent(t.fsmComponent, owner));
                    return;
                }

                // ── bare primitives declared on the action ───────────────────
                // NOT wrappers - ReadRaw hands back a BOXED value, so these must be
                // unboxed rather than cast. Easy to miss precisely because they are
                // not the interesting case: a single FSM turned up 46 of them, all
                // silently marked unsupported until the export census counted them.
                case FsmParamKind.RawBool:   j.Bool("value", value.Unbox<bool>());  return;
                case FsmParamKind.RawInt:    j.Num("value", value.Unbox<int>());    return;
                case FsmParamKind.RawFloat:  j.Num("value", value.Unbox<float>());  return;
                case FsmParamKind.RawString: j.Str("value", value.ToString());      return;

                case FsmParamKind.RawVector2:
                {
                    var v = value.Unbox<UnityEngine.Vector2>();
                    j.Num("x", v.x); j.Num("y", v.y); return;
                }
                case FsmParamKind.RawVector3:
                {
                    var v = value.Unbox<UnityEngine.Vector3>();
                    j.Num("x", v.x); j.Num("y", v.y); j.Num("z", v.z); return;
                }
                case FsmParamKind.RawColor:
                {
                    var c = value.Unbox<UnityEngine.Color>();
                    j.Num("r", c.r); j.Num("g", c.g); j.Num("b", c.b); j.Num("a", c.a); return;
                }
                case FsmParamKind.RawQuaternion:
                {
                    var q = value.Unbox<UnityEngine.Quaternion>();
                    j.Num("x", q.x); j.Num("y", q.y); j.Num("z", q.z); j.Num("w", q.w); return;
                }
                case FsmParamKind.RawRect:
                {
                    var r = value.Unbox<UnityEngine.Rect>();
                    j.Num("x", r.x); j.Num("y", r.y); j.Num("w", r.width); j.Num("h", r.height); return;
                }
                case FsmParamKind.RawEnum:
                {
                    // NAME FIRST, number second. The name is the better identity: it
                    // survives an enum gaining members, and it is what a person
                    // authoring this by hand can actually read - `easeInOutCubic`
                    // rather than 5. The number is emitted alongside as a fallback for
                    // a value with no declared name.
                    //
                    // The read cannot use Unbox<int>(): il2cpp requires the boxed type
                    // to BE Int32 and a boxed `Space` is not. See
                    // FsmReflect.TryReadEnumInt.
                    j.Str("enumType", value.GetIl2CppType().FullName);
                    j.Str("name", value.ToString());
                    if (FsmReflect.TryReadEnumInt(value, out var enumInt, out _))
                        j.Num("value", enumInt);
                    else
                        j.Null("value");
                    return;
                }

                // ── FsmVar: 2953 fields, and I said it would be decoded ──────
                // A tagged union with every slot present. objectType names which slot
                // is live; emitting all of them is simpler than trusting that tag and
                // costs nothing, since an importer reads only the one it needs.
                case FsmParamKind.FsmVar:
                {
                    var fv = value.Cast<FsmVar>();
                    j.Str("variableName", fv.variableName);
                    j.Str("objectType", fv.objectType);
                    j.Bool("useVariable", fv.useVariable);
                    j.Num("float", fv.floatValue);
                    j.Num("int", fv.intValue);
                    j.Bool("bool", fv.boolValue);
                    j.Str("string", fv.stringValue);
                    var v4 = fv.vector4Value;
                    j.Num("x", v4.x); j.Num("y", v4.y); j.Num("z", v4.z); j.Num("w", v4.w);
                    j.Str("objectRef", FsmRef.Encode(fv.objectReference, owner));
                    j.Null("objectCopyTo");
                    return;
                }

                // ── genuinely rare: recorded as unsupported, never dropped ───
                // FsmProperty (324), AnimationCurve (198), FsmArray (2) across 1500
                // FSMs. Emitting a marker means an importer can refuse loudly; a
                // missing key would be indistinguishable from a field that was never
                // there.
                default:
                    j.Str("unsupported", value.GetIl2CppType().Name);
                    return;
            }
        }


        /// <summary>
        /// Write a reference plus its copy instruction.
        ///
        /// copyTo is ALWAYS emitted, and always null from the exporter. It is
        /// authoring intent - "when importing this, bring the target along as a copy
        /// and parent it here, relative to the FSM's owner" - and nothing about the
        /// live graph can tell us whether an author wants that. Emitting the key
        /// anyway makes the field discoverable in a format people hand-edit, which is
        /// worth more than the bytes.
        ///
        /// Note the consequence: an import that ACTS on a copyTo references different
        /// objects than the source did, so its re-export will differ. That is correct
        /// behaviour, not a round-trip regression - byte-identical is a property of
        /// bind mode only.
        /// </summary>
        private static void Ref(Json j, string encoded)
        {
            j.Str("ref", encoded);
            j.Null("copyTo");
        }

        /// <summary>An FSM variable's own value, reusing the parameter writer.</summary>
        private static void WriteNamedValue(Json j, string key, NamedVariable v, Transform owner)
        {
            var typeName = v.GetIl2CppType().Name;

            j.Obj(key);
            switch (typeName)
            {
                case "FsmInt":        j.Num("value", v.Cast<FsmInt>().Value); break;
                case "FsmFloat":      j.Num("value", v.Cast<FsmFloat>().Value); break;
                case "FsmBool":       j.Bool("value", v.Cast<FsmBool>().Value); break;
                case "FsmString":     j.Str("value", v.Cast<FsmString>().Value); break;
                case "FsmGameObject": j.Str("ref", FsmRef.Encode(v.Cast<FsmGameObject>().Value, owner)); break;
                case "FsmObject":     j.Str("ref", FsmRef.Encode(v.Cast<FsmObject>().Value, owner)); break;
                case "FsmMaterial":   j.Str("ref", FsmRef.Encode(v.Cast<FsmMaterial>().Value, owner)); break;
                case "FsmTexture":    j.Str("ref", FsmRef.Encode(v.Cast<FsmTexture>().Value, owner)); break;
                case "FsmVector2":
                { var a = v.Cast<FsmVector2>().Value; j.Num("x", a.x); j.Num("y", a.y); break; }
                case "FsmVector3":
                { var a = v.Cast<FsmVector3>().Value; j.Num("x", a.x); j.Num("y", a.y); j.Num("z", a.z); break; }
                case "FsmColor":
                { var c = v.Cast<FsmColor>().Value; j.Num("r", c.r); j.Num("g", c.g); j.Num("b", c.b); j.Num("a", c.a); break; }
                case "FsmQuaternion":
                { var q = v.Cast<FsmQuaternion>().Value; j.Num("x", q.x); j.Num("y", q.y); j.Num("z", q.z); j.Num("w", q.w); break; }
                case "FsmRect":
                { var r = v.Cast<FsmRect>().Value; j.Num("x", r.x); j.Num("y", r.y); j.Num("w", r.width); j.Num("h", r.height); break; }
                default:
                    j.Str("unsupported", typeName);
                    break;
            }
            j.EndObj();
        }
    }
}
