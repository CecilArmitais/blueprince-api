using System.Collections.Generic;
using System.Text;
using BepInEx.Logging;

namespace BluePrinceAPI
{
    /// <summary>How bad a finding is.</summary>
    public enum ValidationSeverity
    {
        /// <summary>Worth knowing, changes nothing.</summary>
        Info,
        /// <summary>Room will probably work, but something is inconsistent or
        /// rests on an inferred rather than tested claim.</summary>
        Warning,
        /// <summary>Room will not work. Registration is refused.</summary>
        Error,
    }

    /// <summary>
    /// One problem found in a <see cref="RoomDefinition"/>.
    ///
    /// <see cref="Symptom"/> is the point of this whole type. Every failure mode
    /// in the drafting system is silent — across the entire investigation the
    /// game produced zero diagnostic exceptions for a functional break. A
    /// validator that says "RotatorTarget is null" is only half useful; one that
    /// also says "the game will softlock when you open a draft while standing in
    /// this room, and nothing will be logged" is what saves the day of play it
    /// would otherwise take to work that out.
    /// </summary>
    public sealed class ValidationFinding
    {
        public ValidationSeverity Severity { get; }

        /// <summary>Stable machine-readable code, e.g. "RARITY_EMPTY".</summary>
        public string Code { get; }

        /// <summary>What is wrong.</summary>
        public string Message { get; }

        /// <summary>What you would observe if you ignored this. Empty when the
        /// finding is self-explanatory.</summary>
        public string Symptom { get; }

        public ValidationFinding(ValidationSeverity severity, string code, string message, string symptom = null)
        {
            Severity = severity;
            Code     = code;
            Message  = message;
            Symptom  = symptom;
        }

        public override string ToString()
        {
            return string.IsNullOrEmpty(Symptom)
                ? $"[{Code}] {Message}"
                : $"[{Code}] {Message}  --> {Symptom}";
        }
    }

    /// <summary>
    /// The result of a side-effect-free check of a room definition against the
    /// live scene. Nothing is created, registered or modified by producing one.
    /// </summary>
    public sealed class ValidationReport
    {
        private readonly List<ValidationFinding> _findings = new List<ValidationFinding>();

        public ValidationReport(string roomId)
        {
            RoomId = roomId;
        }

        public string RoomId { get; }

        public IReadOnlyList<ValidationFinding> Findings => _findings;

        /// <summary>True when nothing at Error severity was found.</summary>
        public bool IsValid
        {
            get
            {
                for (var i = 0; i < _findings.Count; i++)
                    if (_findings[i].Severity == ValidationSeverity.Error)
                        return false;
                return true;
            }
        }

        public int ErrorCount   => Count(ValidationSeverity.Error);
        public int WarningCount => Count(ValidationSeverity.Warning);

        private int Count(ValidationSeverity s)
        {
            var n = 0;
            for (var i = 0; i < _findings.Count; i++)
                if (_findings[i].Severity == s) n++;
            return n;
        }

        internal void Add(ValidationSeverity severity, string code, string message, string symptom = null)
        {
            _findings.Add(new ValidationFinding(severity, code, message, symptom));
        }

        internal void Error(string code, string message, string symptom = null)
            => Add(ValidationSeverity.Error, code, message, symptom);

        internal void Warn(string code, string message, string symptom = null)
            => Add(ValidationSeverity.Warning, code, message, symptom);

        internal void Info(string code, string message, string symptom = null)
            => Add(ValidationSeverity.Info, code, message, symptom);

        /// <summary>
        /// Write the report to a BepInEx log at severity-appropriate levels.
        /// Errors and warnings carry their symptom on a continuation line, so
        /// the log tells you what to expect as well as what is wrong.
        /// </summary>
        public void LogTo(ManualLogSource log)
        {
            if (log == null) return;

            if (_findings.Count == 0)
            {
                log.LogInfo($"validate '{RoomId}': OK, nothing to report.");
                return;
            }

            var verdict = IsValid ? "OK" : "INVALID";
            log.LogInfo($"validate '{RoomId}': {verdict} - {ErrorCount} error(s), {WarningCount} warning(s)");

            for (var i = 0; i < _findings.Count; i++)
            {
                var f = _findings[i];
                var line = $"    [{f.Code}] {f.Message}";

                switch (f.Severity)
                {
                    case ValidationSeverity.Error:   log.LogError(line);   break;
                    case ValidationSeverity.Warning: log.LogWarning(line); break;
                    default:                         log.LogInfo(line);    break;
                }

                if (!string.IsNullOrEmpty(f.Symptom))
                    log.LogInfo($"        if ignored: {f.Symptom}");
            }
        }

        public override string ToString()
        {
            var sb = new StringBuilder();
            sb.Append(RoomId).Append(": ").Append(IsValid ? "valid" : "INVALID");
            for (var i = 0; i < _findings.Count; i++)
                sb.Append("\n  ").Append(_findings[i]);
            return sb.ToString();
        }
    }
}
