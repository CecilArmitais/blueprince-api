using System.Collections.Generic;
using System.Globalization;
using System.Text;
using HutongGames.PlayMaker;
using UnityEngine;

namespace BluePrinceAPI.FsmTools
{
    /// <summary>
    /// An FSM as JSON, in a form <see cref="FsmImport"/> can rebuild from.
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
        /// <summary>
        /// 2 adds `settings`, `template`, per-state `colorIndex`/`maxLoopCount` and
        /// per-variable `showInInspector`/`tooltip`/`networkSync`. Version 1 documents
        /// still import - every added key is optional and defaults to PlayMaker's own
        /// default - but they cannot carry those settings, which is the point.
        /// </summary>
        public const int SchemaVersion = 2;

        /// <summary>Export an FSM component, using its GameObject as the path root.</summary>
        public static string ToJson(PlayMakerFSM component, bool pretty = true)
            => component == null
                ? null
                : ToJson(component.Fsm, component.transform, pretty, component);

        /// <summary>
        /// Export an FSM. <paramref name="owner"/> is the transform relative paths
        /// are measured from; pass null and every scene reference becomes absolute.
        ///
        /// <paramref name="component"/> is optional and exists for one reason: the
        /// COMPONENT tier is not reachable from an <see cref="Fsm"/>. `fsmTemplate`
        /// lives on PlayMakerFSM, so a document produced without the component cannot
        /// record which template the graph came from.
        /// </summary>
        public static string ToJson(Fsm fsm, Transform owner, bool pretty = true,
                                    PlayMakerFSM component = null)
        {
            if (fsm == null) return null;

            var j = new Json(pretty);
            j.Obj();
            j.Num("schema", SchemaVersion);
            j.Str("name", fsm.name);
            j.Str("startState", fsm.StartState);
            j.Str("description", fsm.description);

            WriteComponent(j, component);

            WriteSettings(j, fsm);
            WriteEvents(j, fsm);
            WriteVariables(j, fsm, owner);
            WriteTransitions(j, "globalTransitions", fsm.GlobalTransitions);
            WriteStates(j, fsm, owner);

            j.EndObj();
            return j.ToString();
        }

        // ── the COMPONENT tier ───────────────────────────────────────────────
        //
        // A tier, not an exception. `template` was first bolted on as a single top-level
        // key next to the graph's own fields, which conflated two objects in one
        // namespace and - worse - meant nobody asked what ELSE lives on the component.
        // The answer was `enabled`: inherited from Behaviour, so it never appeared in a
        // dump of members DECLARED on PlayMakerFSM, and set false on 113 components in
        // this game. A disabled FSM does not run, and import creates components with
        // AddComponent, which is enabled by default - so every one of those would have
        // come back running.
        //
        // Everything else on PlayMakerFSM is the graph itself or runtime state:
        // `eventHandlerComponentsAdded`, and the OnReset/OnValidated/addEventHandlers
        // delegates.
        private static void WriteComponent(Json j, PlayMakerFSM component)
        {
            FsmTemplate template = null;
            if (component != null)
            {
                try { template = component.FsmTemplate; }
                catch (System.Exception) { template = null; }
            }

            // WARN, never refuse. Exporting a templated FSM is legitimate and common -
            // every door in this game is one - but what lands in the document is the
            // TEMPLATE's content, not data belonging to this object, because a templated
            // FSM rebuilds from its template on Init. Two consequences an author is
            // entitled to be told about rather than discover later:
            //
            //   the document is a SNAPSHOT of the template as it is right now, so it
            //   will not follow later changes to that template; and
            //
            //   the object's own serialized graph is NOT what was captured - in this
            //   game the room prefabs store a 71-state door while the template runs 77,
            //   and only the template ever executes.
            if (template != null && component != null)
                Plugin.Logger?.LogWarning(
                    $"FsmExport: '{component.FsmName}' on '{component.transform?.name}' is linked to "
                    + $"template '{template.name}'. The document captures that TEMPLATE's current "
                    + "content, not data stored on this object, and will not follow later changes "
                    + "to it. Check this is the snapshot you wanted.");

            j.Obj("component");

            // An Fsm-only export has no component to read, so it records the state a
            // rebuilt one will have rather than inventing a claim about a source.
            j.Bool("enabled", component == null || component.enabled);

            // The template is a LIVE INSTRUCTION, not a note. The importer links it when
            // present, and a linked FSM is governed by the template from its next Init -
            // so an author who wants a self-contained snapshot removes this field, and one
            // who wants a door that follows the game's own template leaves it. Both are
            // reachable; refusing to link would leave the second with no expression at all.
            j.Str("template", template == null ? null : template.name);
            j.EndObj();
        }

        // ── FSM-level settings ───────────────────────────────────────────────
        //
        // These decide WHICH UNITY MESSAGES THE FSM RESPONDS TO, and PlayMaker does not
        // recompute them from the actions - measured on three subjects, each of which
        // imported with ok=True, produced a byte-identical document, and came back deaf
        // to OnTriggerEnter. 1110 FSMs in this game set handleTriggerEnter and 1021 set
        // handleTriggerExit.
        //
        // Everything here is written even when it holds PlayMaker's default. A settings
        // block that omits its defaults cannot distinguish "false" from "not recorded",
        // which is the same failure the `absent` wrapper marker exists to prevent.
        private static void WriteSettings(Json j, Fsm fsm)
        {
            j.Obj("settings");
            j.Bool("restartOnEnable", fsm.RestartOnEnable);
            j.Bool("resetVariablesOnEnable", fsm.ResetVariablesOnEnable);
            j.Bool("manualUpdate", fsm.ManualUpdate);
            j.Bool("keepDelayedEventsOnStateExit", fsm.KeepDelayedEventsOnStateExit);
            j.Bool("showStateLabel", fsm.ShowStateLabel);
            j.Bool("mouseEvents", fsm.MouseEvents);
            j.Bool("handleLevelLoaded", fsm.HandleLevelLoaded);
            j.Bool("handleTriggerEnter", fsm.HandleTriggerEnter);
            j.Bool("handleTriggerExit", fsm.HandleTriggerExit);
            j.Bool("handleTriggerStay", fsm.HandleTriggerStay);
            j.Bool("handleCollisionEnter", fsm.HandleCollisionEnter);
            j.Bool("handleCollisionExit", fsm.HandleCollisionExit);
            j.Bool("handleCollisionStay", fsm.HandleCollisionStay);
            j.Bool("handleTriggerEnter2D", fsm.HandleTriggerEnter2D);
            j.Bool("handleTriggerExit2D", fsm.HandleTriggerExit2D);
            j.Bool("handleTriggerStay2D", fsm.HandleTriggerStay2D);
            j.Bool("handleCollisionEnter2D", fsm.HandleCollisionEnter2D);
            j.Bool("handleCollisionExit2D", fsm.HandleCollisionExit2D);
            j.Bool("handleCollisionStay2D", fsm.HandleCollisionStay2D);
            j.Bool("handleParticleCollision", fsm.HandleParticleCollision);
            j.Bool("handleControllerColliderHit", fsm.HandleControllerColliderHit);
            j.Bool("handleJointBreak", fsm.HandleJointBreak);
            j.Bool("handleJointBreak2D", fsm.HandleJointBreak2D);
            j.Bool("handleOnGUI", fsm.HandleOnGUI);
            j.Bool("handleFixedUpdate", fsm.HandleFixedUpdate);
            j.Bool("handleLateUpdate", fsm.HandleLateUpdate);
            j.Bool("handleApplicationEvents", fsm.HandleApplicationEvents);
            j.Bool("handleAnimatorMove", fsm.HandleAnimatorMove);
            j.Bool("handleAnimatorIK", fsm.HandleAnimatorIK);
            j.Bool("handleLegacyNetworking", fsm.HandleLegacyNetworking);
            j.EndObj();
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
                    // showInInspector is not cosmetic: it is what exposes a variable on
                    // the component's inspector and to templates. 6124 variables set it.
                    j.Bool("showInInspector", v.ShowInInspector);
                    j.Str("tooltip", v.Tooltip);
                    j.Bool("networkSync", v.NetworkSync);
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
                    // maxLoopCount is the per-state re-entry guard - 3880 states set it,
                    // and it has no setter, so it is reached by reflection both ways.
                    j.Num("maxLoopCount", FsmReflect.GetStateMaxLoopCount(s));
                    j.Num("colorIndex", s.ColorIndex);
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

                // ── FsmArray ─────────────────────────────────────────────────
                // Every one of the 307 in this game is BOUND, so every one is already
                // handled by the `var` short-circuit above and never reaches here. This
                // is the unbound case: a literal array carried by the action itself.
                // Unexercised by any measured content and written anyway, because the
                // alternative is a format with a hole in it that nobody discovers until
                // a document arrives carrying one.
                case FsmParamKind.FsmArray:
                {
                    var fa = value.Cast<FsmArray>();
                    j.Str("elementType", fa.ElementType.ToString());
                    j.Str("objectTypeName", fa.ObjectTypeName);
                    j.Arr("items");
                    var vals = fa.Values;
                    for (var i = 0; vals != null && i < vals.Length; i++)
                    {
                        j.Obj();
                        WriteArrayElement(j, fa.ElementType, vals[i], owner);
                        j.EndObj();
                    }
                    j.EndArr();
                    return;
                }

                // ── FsmProperty: 1955 FSMs, 8215 parameters ──────────────────
                // The single biggest blocker. It is a late-bound property accessor: a
                // target object, a type name, a property name, and FIFTEEN typed value
                // slots of which one is live. Every slot is written, for the same reason
                // FsmVar writes all of its own - trusting the type tag to say which one
                // matters is one more thing an importer can get wrong, and the unused
                // slots cost almost nothing.
                //
                // TargetTypeName and PropertyName are the identity that survives; the
                // resolved Type/MemberInfo are runtime caches PlayMaker rebuilds.
                case FsmParamKind.FsmProperty:
                {
                    var p = value.Cast<FsmProperty>();
                    j.Str("targetTypeName", p.TargetTypeName);
                    j.Str("propertyName", p.PropertyName);
                    j.Str("propertyType", p.PropertyType == null ? null : p.PropertyType.FullName);
                    j.Bool("setProperty", p.setProperty);

                    PropertySlot(j, "target", p.TargetObject, FsmParamKind.FsmObject, owner);
                    PropertySlot(j, "bool", p.BoolParameter, FsmParamKind.FsmBool, owner);
                    PropertySlot(j, "float", p.FloatParameter, FsmParamKind.FsmFloat, owner);
                    PropertySlot(j, "int", p.IntParameter, FsmParamKind.FsmInt, owner);
                    PropertySlot(j, "gameObject", p.GameObjectParameter, FsmParamKind.FsmGameObject, owner);
                    PropertySlot(j, "string", p.StringParameter, FsmParamKind.FsmString, owner);
                    PropertySlot(j, "vector2", p.Vector2Parameter, FsmParamKind.FsmVector2, owner);
                    PropertySlot(j, "vector3", p.Vector3Parameter, FsmParamKind.FsmVector3, owner);
                    PropertySlot(j, "rect", p.RectParamater, FsmParamKind.FsmRect, owner);
                    PropertySlot(j, "quaternion", p.QuaternionParameter, FsmParamKind.FsmQuaternion, owner);
                    PropertySlot(j, "object", p.ObjectParameter, FsmParamKind.FsmObject, owner);
                    PropertySlot(j, "material", p.MaterialParameter, FsmParamKind.FsmMaterial, owner);
                    PropertySlot(j, "texture", p.TextureParameter, FsmParamKind.FsmTexture, owner);
                    PropertySlot(j, "color", p.ColorParameter, FsmParamKind.FsmColor, owner);
                    PropertySlot(j, "enum", p.EnumParameter, FsmParamKind.FsmEnum, owner);
                    return;
                }

                // ── AnimationCurve: 1083 FSMs, 3219 parameters ───────────────
                // Previously emitted as an `unsupported` marker, which made every one of
                // those FSMs unimportable. The wrapper is FsmAnimationCurve and the
                // payload is a plain UnityEngine.AnimationCurve, so the keyframes are
                // the data - including the WEIGHTS and weighted mode, which a
                // four-argument Keyframe constructor silently drops.
                case FsmParamKind.AnimationCurve:
                {
                    var fc = value.Cast<FsmAnimationCurve>();
                    var curve = fc.curve;
                    if (curve == null) { j.Null("keys"); return; }

                    j.Num("preWrapMode", (int)curve.preWrapMode);
                    j.Num("postWrapMode", (int)curve.postWrapMode);
                    j.Arr("keys");
                    var keys = curve.keys;
                    for (var i = 0; keys != null && i < keys.Length; i++)
                    {
                        var k = keys[i];
                        j.Obj();
                        j.Num("time", k.time);
                        j.Num("value", k.value);
                        j.Num("inTangent", k.inTangent);
                        j.Num("outTangent", k.outTangent);
                        j.Num("inWeight", k.inWeight);
                        j.Num("outWeight", k.outWeight);
                        j.Num("weightedMode", (int)k.weightedMode);
                        j.EndObj();
                    }
                    j.EndArr();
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
        /// One element of an unbound FsmArray, written by the array's ELEMENT TYPE.
        ///
        /// The elements arrive as a boxed <c>Object[]</c>, so they are unboxed by the
        /// declared type rather than by inspecting each one - the same reason RawInt and
        /// friends unbox rather than cast. An element type this does not handle is marked
        /// unsupported instead of guessed at, so an importer refuses loudly.
        /// </summary>
        private static void WriteArrayElement(Json j, VariableType type,
                                              Il2CppSystem.Object element, Transform owner)
        {
            if (element == null) { j.Bool("absent", true); return; }

            switch (type)
            {
                case VariableType.Int:    j.Num("value", element.Unbox<int>());   return;
                case VariableType.Float:  j.Num("value", element.Unbox<float>()); return;
                case VariableType.Bool:   j.Bool("value", element.Unbox<bool>()); return;
                case VariableType.String: j.Str("value", element.ToString());     return;

                case VariableType.GameObject:
                case VariableType.Object:
                case VariableType.Material:
                case VariableType.Texture:
                    Ref(j, FsmRef.Encode(element.TryCast<Object>(), owner));
                    return;

                default:
                    j.Str("unsupported", type.ToString());
                    return;
            }
        }

        /// <summary>
        /// One of FsmProperty's typed slots, as a named sub-object.
        ///
        /// A null slot is written with the same `absent` marker a missing parameter
        /// wrapper uses, because it is the same distinction: no wrapper at all, versus a
        /// wrapper holding a value.
        /// </summary>
        private static void PropertySlot(Json j, string key, Il2CppSystem.Object wrapper,
                                         FsmParamKind kind, Transform owner)
        {
            j.Obj(key);
            if (wrapper == null) j.Bool("absent", true);
            else WriteWrapperBody(j, wrapper, kind, owner);
            j.EndObj();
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

                // Same keys the PARAMETER encoding uses for these types, so the importer
                // can rebuild a variable through exactly the same builders instead of a
                // parallel set that would drift.
                case "FsmEnum":
                {
                    var e = v.Cast<FsmEnum>();
                    j.Str("enumType", e.EnumType?.FullName);
                    j.Str("value", e.Value == null ? null : e.Value.ToString());
                    break;
                }
                case "FsmArray":
                {
                    // A VARIABLE holds values rather than referencing one, so this is the
                    // unbound array path - and 216 of these exist, which is what makes it
                    // exercised rather than speculative.
                    var fa = v.Cast<FsmArray>();
                    j.Str("elementType", fa.ElementType.ToString());
                    j.Str("objectTypeName", fa.ObjectTypeName);
                    j.Arr("items");
                    var vals = fa.Values;
                    for (var i = 0; vals != null && i < vals.Length; i++)
                    {
                        j.Obj();
                        WriteArrayElement(j, fa.ElementType, vals[i], owner);
                        j.EndObj();
                    }
                    j.EndArr();
                    break;
                }

                default:
                    j.Str("unsupported", typeName);
                    break;
            }
            j.EndObj();
        }

        // ── the writer ───────────────────────────────────────────────────────
        //
        // PRIVATE AND NESTED, because it has exactly one consumer and always did.
        // It is not a general-purpose JSON writer that FsmExport happens to use; it
        // is the half of the export format that decides byte layout, and the two
        // only make sense read together.

        /// <summary>
        /// A tiny, deterministic JSON writer.
        ///
        /// Hand-rolled rather than System.Text.Json for one reason: the acceptance
        /// criterion for the export format is that export -> import -> export is
        /// BYTE-IDENTICAL.
        /// That needs guaranteed property ordering and guaranteed number formatting, and
        /// a reflection-driven serializer gives neither by contract - it gives whatever
        /// it happens to do this version. Emitting in call order makes ordering the
        /// author's problem, which is where it belongs.
        ///
        /// Numbers use InvariantCulture explicitly. A machine with a comma decimal
        /// separator would otherwise emit 1,5 and produce a file that is not JSON at
        /// all - the classic silent locale bug, and this project has enough silent
        /// failures without inviting one.
        /// </summary>
        private sealed class Json
        {
            private readonly StringBuilder _sb = new StringBuilder();
            private readonly List<bool> _first = new List<bool>();
            private readonly bool _pretty;
            private int _depth;

            public Json(bool pretty = true) { _pretty = pretty; }

            public override string ToString() => _sb.ToString();

            // ── structure ────────────────────────────────────────────────────────

            public Json Obj()            { Sep(); _sb.Append('{'); Push(); return this; }
            public Json Obj(string name) { Sep(); Key(name); _sb.Append('{'); Push(); return this; }
            public Json EndObj()         { Pop(); NewLine(); _sb.Append('}'); return this; }

            public Json Arr(string name) { Sep(); Key(name); _sb.Append('['); Push(); return this; }
            public Json EndArr()         { Pop(); NewLine(); _sb.Append(']'); return this; }

            // ── values ───────────────────────────────────────────────────────────

            public Json Str(string name, string value)
            {
                Sep(); Key(name);
                if (value == null) _sb.Append("null"); else Quote(value);
                return this;
            }

            public Json Num(string name, int value)
            {
                Sep(); Key(name);
                _sb.Append(value.ToString(CultureInfo.InvariantCulture));
                return this;
            }

            public Json Num(string name, float value)
            {
                Sep(); Key(name);
                // "R" round-trips exactly; the default format silently loses precision,
                // which would break byte-identical re-export on any awkward float.
                var text = value.ToString("R", CultureInfo.InvariantCulture);

                // JSON HAS NO LITERAL for Infinity, -Infinity or NaN, and "R" renders them
                // bare - so a single FsmFloat holding one made the ENTIRE document
                // unparseable, not just that field. Measured: exactly one FSM in 12037
                // does it, `__SYSTEM/HUD/TURN OFF WITH UI/Detector Panel`, comparing
                // `Distance to Closest Metal` against Infinity as an always-greater
                // sentinel. Deliberate authoring, and a document we could neither
                // re-import nor round-trip.
                //
                // Quoted is what System.Text.Json does under
                // AllowNamedFloatingPointLiterals, so this is the conventional encoding
                // rather than an invention, and it still round-trips exactly: the reader
                // maps the three names back and a re-export writes the same bytes.
                if (float.IsNaN(value) || float.IsInfinity(value)) Quote(text);
                else _sb.Append(text);
                return this;
            }

            public Json Bool(string name, bool value)
            {
                Sep(); Key(name);
                _sb.Append(value ? "true" : "false");
                return this;
            }

            public Json Null(string name) { Sep(); Key(name); _sb.Append("null"); return this; }

            /// <summary>A bare string element, for use inside an array.</summary>
            public Json StrItem(string value)
            {
                Sep();
                if (value == null) _sb.Append("null"); else Quote(value);
                return this;
            }

            // ── internals ────────────────────────────────────────────────────────

            private void Push() { _first.Add(true); _depth++; }

            private void Pop()
            {
                _depth--;
                if (_first.Count > 0) _first.RemoveAt(_first.Count - 1);
            }

            private void Sep()
            {
                if (_first.Count == 0) return;
                var i = _first.Count - 1;
                if (_first[i]) _first[i] = false;
                else _sb.Append(',');
                NewLine();
            }

            private void NewLine()
            {
                if (!_pretty) return;
                _sb.Append('\n');
                for (var i = 0; i < _depth; i++) _sb.Append("  ");
            }

            private void Key(string name)
            {
                if (name == null) return;
                Quote(name);
                _sb.Append(':');
                if (_pretty) _sb.Append(' ');
            }

            private void Quote(string s)
            {
                _sb.Append('"');
                for (var i = 0; i < s.Length; i++)
                {
                    var c = s[i];
                    switch (c)
                    {
                        case '"':  _sb.Append("\\\""); break;
                        case '\\': _sb.Append("\\\\"); break;
                        case '\n': _sb.Append("\\n");  break;
                        case '\r': _sb.Append("\\r");  break;
                        case '\t': _sb.Append("\\t");  break;
                        default:
                            // Control characters must be escaped; everything else -
                            // including non-ASCII - is emitted as-is, since the file is
                            // UTF-8 and PlayMaker state names are not always ASCII.
                            if (c < 0x20) _sb.Append("\\u").Append(((int)c).ToString("x4", CultureInfo.InvariantCulture));
                            else _sb.Append(c);
                            break;
                    }
                }
                _sb.Append('"');
            }
        }
    }
}
