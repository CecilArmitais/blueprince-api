using System.Collections.Generic;
using System.Globalization;
using System.Text;

namespace BluePrinceAPI.FsmTools
{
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
    internal sealed class Json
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
