using System;
using System.Collections.Generic;
using System.Globalization;
using System.Text;
using UnityEngine;

namespace KomariAR.Settings
{
    /// <summary>
    /// PC ゲートウェイの /v1/context でやり取りする作業コンテキスト本体（5 項目＋更新時刻）。
    /// </summary>
    public sealed class ContextDocument
    {
        public string Purpose { get; set; } = string.Empty;
        public string Discussion { get; set; } = string.Empty;
        public string CurrentIssue { get; set; } = string.Empty;
        public List<string> Ideas { get; } = new List<string>();
        public List<string> OpenIssues { get; } = new List<string>();
        public string UpdatedAt { get; set; }

        public ContextDocument Clone()
        {
            var copy = new ContextDocument
            {
                Purpose = Purpose ?? string.Empty,
                Discussion = Discussion ?? string.Empty,
                CurrentIssue = CurrentIssue ?? string.Empty,
                UpdatedAt = UpdatedAt,
            };
            copy.Ideas.AddRange(Ideas);
            copy.OpenIssues.AddRange(OpenIssues);
            return copy;
        }
    }

    /// <summary>直近の自動整理・手動整理の結果。</summary>
    public sealed class ContextIntegrationRecord
    {
        public string Time { get; }
        public string Status { get; }
        public int ElapsedMs { get; }

        public ContextIntegrationRecord(string time, string status, int elapsedMs)
        {
            Time = time ?? string.Empty;
            Status = status ?? string.Empty;
            ElapsedMs = elapsedMs;
        }
    }

    /// <summary>PC → PICO の受信メッセージ基底型。</summary>
    public abstract class ContextServerMessage
    {
        public string Type { get; }

        protected ContextServerMessage(string type)
        {
            Type = type;
        }
    }

    public sealed class ContextStateMessage : ContextServerMessage
    {
        public int Revision { get; }
        public ContextDocument Context { get; }
        public bool Integrating { get; }
        public bool Consulting { get; }
        public bool Listening { get; }
        public int PendingCount { get; }
        public ContextIntegrationRecord LastIntegration { get; }

        public ContextStateMessage(
            int revision,
            ContextDocument context,
            bool integrating,
            bool consulting,
            bool listening,
            int pendingCount,
            ContextIntegrationRecord lastIntegration)
            : base(ContextMessages.TypeState)
        {
            Revision = revision;
            Context = context ?? new ContextDocument();
            Integrating = integrating;
            Consulting = consulting;
            Listening = listening;
            PendingCount = pendingCount;
            LastIntegration = lastIntegration;
        }
    }

    public sealed class ContextSavedMessage : ContextServerMessage
    {
        public int Revision { get; }

        public ContextSavedMessage(int revision)
            : base(ContextMessages.TypeSaved)
        {
            Revision = revision;
        }
    }

    public sealed class ContextConflictMessage : ContextServerMessage
    {
        public int Revision { get; }

        public ContextConflictMessage(int revision)
            : base(ContextMessages.TypeConflict)
        {
            Revision = revision;
        }
    }

    public sealed class ContextIntegrationMessage : ContextServerMessage
    {
        public string Status { get; }

        public ContextIntegrationMessage(string status)
            : base(ContextMessages.TypeIntegration)
        {
            Status = status ?? string.Empty;
        }
    }

    public sealed class ContextPongMessage : ContextServerMessage
    {
        public ContextPongMessage()
            : base(ContextMessages.TypePong)
        {
        }
    }

    public sealed class ContextErrorMessage : ContextServerMessage
    {
        public string Code { get; }

        public ContextErrorMessage(string code)
            : base(ContextMessages.TypeError)
        {
            Code = code ?? string.Empty;
        }
    }

    /// <summary>
    /// /v1/context の JSON メッセージ組み立て・解釈・上限切り詰め・状態表示整形を担う純粋 C# クラス。
    /// </summary>
    public static class ContextMessages
    {
        public const int ProtocolVersion = 1;
        public const int MaxTextLength = 200;
        public const int MaxListItems = 8;
        public const int MaxListItemLength = 60;
        public const int MaxMessageBytes = 16 * 1024;

        public const string TypeHello = "hello";
        public const string TypeSave = "save";
        public const string TypeIntegrate = "integrate";
        public const string TypePing = "ping";

        public const string TypeState = "state";
        public const string TypeSaved = "saved";
        public const string TypeConflict = "conflict";
        public const string TypeIntegration = "integration";
        public const string TypePong = "pong";
        public const string TypeError = "error";

        public const string IntegrationStarted = "started";
        public const string IntegrationEmpty = "empty";
        public const string IntegrationConsulting = "consulting";
        public const string IntegrationIntegrating = "integrating";
        public const string IntegrationBackoff = "backoff";
        public const string IntegrationUnavailable = "unavailable";

        public const string LastIntegrationSuccess = "success";
        public const string LastIntegrationFailed = "failed";
        public const string LastIntegrationCancelled = "cancelled";

        const float k_InitialReconnectDelaySeconds = 1f;
        const float k_MaxReconnectDelaySeconds = 8f;
        // 1 * 2^3 = 8 秒が上限。
        const int k_MaxReconnectBackoffShift = 3;

        [Serializable]
        sealed class TypeEnvelopeDto
        {
            public string type = string.Empty;
        }

        [Serializable]
        sealed class HelloMessageDto
        {
            public string type = TypeHello;
            public int v = ProtocolVersion;
        }

        [Serializable]
        sealed class SaveContextDto
        {
            public string purpose = string.Empty;
            public string discussion = string.Empty;
            public string current_issue = string.Empty;
            public string[] ideas = Array.Empty<string>();
            public string[] open_issues = Array.Empty<string>();
        }

        [Serializable]
        sealed class SaveMessageDto
        {
            public string type = TypeSave;
            public int revision = 0;
            public SaveContextDto context = new SaveContextDto();
        }

        [Serializable]
        sealed class StateContextDto
        {
            public string purpose = string.Empty;
            public string discussion = string.Empty;
            public string current_issue = string.Empty;
            public string[] ideas = Array.Empty<string>();
            public string[] open_issues = Array.Empty<string>();
            public string updated_at = string.Empty;
        }

        [Serializable]
        sealed class LastIntegrationDto
        {
            public string time = string.Empty;
            public string status = string.Empty;
            public int elapsed_ms = 0;
        }

        [Serializable]
        sealed class StateMessageDto
        {
            public string type = string.Empty;
            public int revision = 0;
            public StateContextDto context = null;
            public bool integrating = false;
            public bool consulting = false;
            public bool listening = false;
            public int pending_count = 0;
            public LastIntegrationDto last_integration = null;
        }

        [Serializable]
        sealed class RevisionMessageDto
        {
            public string type = string.Empty;
            public int revision = 0;
        }

        [Serializable]
        sealed class IntegrationMessageDto
        {
            public string type = string.Empty;
            public string status = string.Empty;
        }

        [Serializable]
        sealed class ErrorMessageDto
        {
            public string type = string.Empty;
            public string code = string.Empty;
        }

        public static string BuildHello()
        {
            return JsonUtility.ToJson(new HelloMessageDto
            {
                type = TypeHello,
                v = ProtocolVersion,
            });
        }

        public static string BuildIntegrate()
        {
            return JsonUtility.ToJson(new TypeEnvelopeDto { type = TypeIntegrate });
        }

        public static string BuildPing()
        {
            return JsonUtility.ToJson(new TypeEnvelopeDto { type = TypePing });
        }

        /// <summary>
        /// 編集内容を上限内に切り詰めて save メッセージ JSON を組み立てる。
        /// </summary>
        public static string BuildSave(int revision, ContextDocument document, out bool wasTruncated)
        {
            var clamped = ClampDocument(document, out wasTruncated);
            var dto = new SaveMessageDto
            {
                type = TypeSave,
                revision = revision,
                context = new SaveContextDto
                {
                    purpose = clamped.Purpose,
                    discussion = clamped.Discussion,
                    current_issue = clamped.CurrentIssue,
                    ideas = clamped.Ideas.ToArray(),
                    open_issues = clamped.OpenIssues.ToArray(),
                },
            };
            return JsonUtility.ToJson(dto);
        }

        /// <summary>
        /// サーバーからの JSON を解釈する。未知の type や不正・上限超過の JSON は false を返して無視する。
        /// </summary>
        public static bool TryParse(string json, out ContextServerMessage message)
        {
            message = null;
            if (string.IsNullOrWhiteSpace(json))
                return false;

            if (Encoding.UTF8.GetByteCount(json) > MaxMessageBytes)
                return false;

            TypeEnvelopeDto envelope;
            try
            {
                envelope = JsonUtility.FromJson<TypeEnvelopeDto>(json);
            }
            catch (Exception)
            {
                return false;
            }

            if (envelope == null || string.IsNullOrEmpty(envelope.type))
                return false;

            try
            {
                switch (envelope.type)
                {
                    case TypeState:
                        message = ParseState(json);
                        return message != null;
                    case TypeSaved:
                        var savedDto = JsonUtility.FromJson<RevisionMessageDto>(json);
                        if (savedDto == null)
                            return false;
                        message = new ContextSavedMessage(savedDto.revision);
                        return true;
                    case TypeConflict:
                        var conflictDto = JsonUtility.FromJson<RevisionMessageDto>(json);
                        if (conflictDto == null)
                            return false;
                        message = new ContextConflictMessage(conflictDto.revision);
                        return true;
                    case TypeIntegration:
                        var integrationDto = JsonUtility.FromJson<IntegrationMessageDto>(json);
                        if (integrationDto == null)
                            return false;
                        message = new ContextIntegrationMessage(integrationDto.status);
                        return true;
                    case TypePong:
                        message = new ContextPongMessage();
                        return true;
                    case TypeError:
                        var errorDto = JsonUtility.FromJson<ErrorMessageDto>(json);
                        if (errorDto == null)
                            return false;
                        message = new ContextErrorMessage(errorDto.code);
                        return true;
                    default:
                        // 知らない type は将来の拡張とみなして無視する。
                        return false;
                }
            }
            catch (Exception)
            {
                return false;
            }
        }

        /// <summary>文章項目・一覧項目をすべてプロトコル上限内に切り詰めた複製を返す。</summary>
        public static ContextDocument ClampDocument(ContextDocument source, out bool wasTruncated)
        {
            wasTruncated = false;
            var result = new ContextDocument();
            if (source == null)
                return result;

            result.Purpose = TruncateText(source.Purpose, MaxTextLength, out var purposeTruncated);
            result.Discussion = TruncateText(source.Discussion, MaxTextLength, out var discussionTruncated);
            result.CurrentIssue = TruncateText(source.CurrentIssue, MaxTextLength, out var issueTruncated);
            result.UpdatedAt = source.UpdatedAt;

            var ideasTruncated = ClampList(source.Ideas, result.Ideas);
            var openIssuesTruncated = ClampList(source.OpenIssues, result.OpenIssues);

            wasTruncated = purposeTruncated || discussionTruncated || issueTruncated ||
                           ideasTruncated || openIssuesTruncated;
            return result;
        }

        /// <summary>Unicode コードポイント数を返す（PC 側 Python の len() と一致させる）。</summary>
        public static int CountCodePoints(string value)
        {
            if (string.IsNullOrEmpty(value))
                return 0;

            var count = 0;
            for (var i = 0; i < value.Length; i++)
            {
                if (char.IsHighSurrogate(value[i]) && i + 1 < value.Length && char.IsLowSurrogate(value[i + 1]))
                    i++;
                count++;
            }

            return count;
        }

        /// <summary>文字列を指定コードポイント数以内に切り詰める（サロゲートペアの分断を避ける）。</summary>
        public static string TruncateText(string value, int maxLength, out bool wasTruncated)
        {
            wasTruncated = false;
            if (string.IsNullOrEmpty(value))
                return string.Empty;

            if (maxLength <= 0)
            {
                wasTruncated = value.Length > 0;
                return string.Empty;
            }

            var codePoints = 0;
            for (var i = 0; i < value.Length; i++)
            {
                var step = char.IsHighSurrogate(value[i]) && i + 1 < value.Length && char.IsLowSurrogate(value[i + 1])
                    ? 2
                    : 1;
                if (codePoints >= maxLength)
                {
                    wasTruncated = true;
                    return value.Substring(0, i);
                }

                codePoints++;
                i += step - 1;
            }

            return value;
        }

        /// <summary>既存の文章の末尾に新しい発話を追記し、上限 200 文字以内に収める。</summary>
        public static string AppendText(string existing, string addition, int maxLength, out bool wasTruncated)
        {
            var cleanedAddition = (addition ?? string.Empty).Trim();
            if (cleanedAddition.Length == 0)
                return TruncateText(existing, maxLength, out wasTruncated);

            var baseText = (existing ?? string.Empty).TrimEnd();
            var combined = baseText.Length == 0
                ? cleanedAddition
                : baseText + "\n" + cleanedAddition;
            return TruncateText(combined, maxLength, out wasTruncated);
        }

        /// <summary>再接続の待機秒数（1・2・4・8 秒、最大 8 秒）を返す。</summary>
        public static float GetReconnectDelaySeconds(int failureCount)
        {
            if (failureCount <= 0)
                return k_InitialReconnectDelaySeconds;

            var shift = Math.Min(failureCount, k_MaxReconnectBackoffShift);
            var delay = k_InitialReconnectDelaySeconds * (1 << shift);
            return Math.Min(delay, k_MaxReconnectDelaySeconds);
        }

        /// <summary>ISO 8601 時刻を指定タイムゾーン（既定は端末の現地時刻）の HH:mm に変換する。</summary>
        public static bool TryFormatLocalHourMinute(string iso8601, out string formatted, TimeZoneInfo targetTimeZone = null)
        {
            formatted = string.Empty;
            if (string.IsNullOrWhiteSpace(iso8601))
                return false;

            if (!DateTimeOffset.TryParse(
                    iso8601,
                    CultureInfo.InvariantCulture,
                    DateTimeStyles.RoundtripKind,
                    out var parsed))
            {
                return false;
            }

            var zone = targetTimeZone ?? TimeZoneInfo.Local;
            var localTime = TimeZoneInfo.ConvertTime(parsed, zone);
            formatted = localTime.ToString("HH:mm", CultureInfo.InvariantCulture);
            return true;
        }

        /// <summary>last_integration.status を日本語表示へ変換する。</summary>
        public static string FormatLastIntegrationStatus(string status)
        {
            switch (status)
            {
                case LastIntegrationSuccess:
                    return "成功";
                case LastIntegrationFailed:
                    return "失敗";
                case LastIntegrationCancelled:
                    return "中断";
                default:
                    return string.IsNullOrEmpty(status) ? "不明" : status;
            }
        }

        /// <summary>「いますぐ整理」の返答 status をユーザー向けメッセージへ変換する。</summary>
        public static string FormatIntegrationResponse(string status)
        {
            switch (status)
            {
                case IntegrationStarted:
                    return "整理を始めました…";
                case IntegrationEmpty:
                    return "未整理の発言がありません";
                case IntegrationConsulting:
                    return "相談中は整理を保留しています";
                case IntegrationIntegrating:
                    return "すでに整理中です";
                case IntegrationBackoff:
                    return "失敗の直後のため少し待ってから試してください";
                case IntegrationUnavailable:
                    return "モデルの準備中です";
                default:
                    return string.Empty;
            }
        }

        /// <summary>サーバーからの error.code を日本語メッセージへ変換する。</summary>
        public static string FormatErrorCode(string code)
        {
            switch (code)
            {
                case "bad_request":
                    return "送信内容が正しくないため操作できませんでした";
                case "unsupported_version":
                    return "PC 側とバージョンが合いません";
                default:
                    return "操作に失敗しました";
            }
        }

        /// <summary>タブ上部に表示する状態 1 行を組み立てる。</summary>
        public static string FormatStatusLine(
            bool isConnected,
            bool hasConnectionFailed,
            ContextStateMessage state,
            TimeZoneInfo targetTimeZone = null)
        {
            if (!isConnected)
            {
                return hasConnectionFailed
                    ? "PC につながりません（ゲートウェイを起動し、USB でつないでください）"
                    : "接続中";
            }

            if (state == null)
                return "接続中";

            var parts = new List<string>(4);
            if (state.Integrating)
                parts.Add("整理中…");
            else if (state.Consulting)
                parts.Add("相談中は整理を保留しています");

            if (state.LastIntegration != null)
            {
                var statusLabel = FormatLastIntegrationStatus(state.LastIntegration.Status);
                if (TryFormatLocalHourMinute(state.LastIntegration.Time, out var hm, targetTimeZone))
                    parts.Add($"最後の整理：{hm}（{statusLabel}）");
                else
                    parts.Add($"最後の整理（{statusLabel}）");
            }

            if (state.PendingCount > 0)
                parts.Add($"未整理の発言：{state.PendingCount} 件");

            if (state.Listening)
                parts.Add("独り言を記録中");

            return parts.Count > 0 ? string.Join(" ／ ", parts) : "PC に接続済み";
        }

        static ContextStateMessage ParseState(string json)
        {
            var dto = JsonUtility.FromJson<StateMessageDto>(json);
            if (dto == null)
                return null;

            var document = new ContextDocument();
            if (IsTopLevelPropertyPresentAndNonNull(json, "context") && dto.context != null)
            {
                document.Purpose = dto.context.purpose ?? string.Empty;
                document.Discussion = dto.context.discussion ?? string.Empty;
                document.CurrentIssue = dto.context.current_issue ?? string.Empty;
                document.UpdatedAt = string.IsNullOrWhiteSpace(dto.context.updated_at)
                    ? null
                    : dto.context.updated_at;

                if (dto.context.ideas != null)
                {
                    foreach (var item in dto.context.ideas)
                    {
                        if (item != null)
                            document.Ideas.Add(item);
                    }
                }

                if (dto.context.open_issues != null)
                {
                    foreach (var item in dto.context.open_issues)
                    {
                        if (item != null)
                            document.OpenIssues.Add(item);
                    }
                }
            }

            ContextIntegrationRecord lastIntegration = null;
            if (IsTopLevelPropertyPresentAndNonNull(json, "last_integration") && dto.last_integration != null)
            {
                lastIntegration = new ContextIntegrationRecord(
                    dto.last_integration.time,
                    dto.last_integration.status,
                    dto.last_integration.elapsed_ms);
            }

            return new ContextStateMessage(
                dto.revision,
                document,
                dto.integrating,
                dto.consulting,
                dto.listening,
                Math.Max(0, dto.pending_count),
                lastIntegration);
        }

        static bool ClampList(List<string> source, List<string> destination)
        {
            var truncated = false;
            if (source == null)
                return false;

            for (var i = 0; i < source.Count; i++)
            {
                if (destination.Count >= MaxListItems)
                {
                    truncated = true;
                    break;
                }

                var item = TruncateText(source[i], MaxListItemLength, out var itemTruncated);
                if (itemTruncated)
                    truncated = true;
                destination.Add(item);
            }

            return truncated;
        }

        // JsonUtility はネストされたオブジェクトが JSON 上 null でも空インスタンスを生成するため、
        // トップレベルの該当プロパティが null 以外で存在するかを直接確認する。
        static bool IsTopLevelPropertyPresentAndNonNull(string json, string propertyName)
        {
            if (!TryFindTopLevelPropertyValueRange(json, propertyName, out var start, out var length))
                return false;

            return !(length == 4 && string.CompareOrdinal(json, start, "null", 0, 4) == 0);
        }

        static bool TryFindTopLevelPropertyValueRange(
            string json,
            string propertyName,
            out int valueStart,
            out int valueLength)
        {
            valueStart = -1;
            valueLength = 0;

            var length = json.Length;
            var index = 0;
            SkipWhitespace(json, ref index);
            if (index >= length || json[index] != '{')
                return false;

            index++;
            while (index < length)
            {
                SkipWhitespace(json, ref index);
                if (index >= length || json[index] == '}')
                    return false;

                if (json[index] == ',')
                {
                    index++;
                    continue;
                }

                if (!TryReadJsonString(json, ref index, out var key))
                    return false;

                SkipWhitespace(json, ref index);
                if (index >= length || json[index] != ':')
                    return false;

                index++;
                SkipWhitespace(json, ref index);
                var start = index;
                if (!TrySkipJsonValue(json, ref index))
                    return false;

                if (string.Equals(key, propertyName, StringComparison.Ordinal))
                {
                    valueStart = start;
                    valueLength = index - start;
                    return true;
                }
            }

            return false;
        }

        static void SkipWhitespace(string json, ref int index)
        {
            while (index < json.Length && char.IsWhiteSpace(json[index]))
                index++;
        }

        static bool TryReadJsonString(string json, ref int index, out string value)
        {
            value = null;
            if (index >= json.Length || json[index] != '"')
                return false;

            var contentStart = index + 1;
            index++;
            while (index < json.Length)
            {
                var currentChar = json[index];
                if (currentChar == '\\')
                {
                    index += 2;
                    continue;
                }

                if (currentChar == '"')
                {
                    value = json.Substring(contentStart, index - contentStart);
                    index++;
                    return true;
                }

                index++;
            }

            return false;
        }

        static bool TrySkipJsonValue(string json, ref int index)
        {
            if (index >= json.Length)
                return false;

            var leadChar = json[index];
            if (leadChar == '"')
                return TryReadJsonString(json, ref index, out _);

            if (leadChar == '{' || leadChar == '[')
                return TrySkipCompositeJsonValue(json, ref index);

            var valueStart = index;
            while (index < json.Length)
            {
                var currentChar = json[index];
                if (currentChar == ',' || currentChar == '}' || currentChar == ']' || char.IsWhiteSpace(currentChar))
                    break;

                index++;
            }

            return index > valueStart;
        }

        static bool TrySkipCompositeJsonValue(string json, ref int index)
        {
            var depth = 0;
            while (index < json.Length)
            {
                var currentChar = json[index];
                if (currentChar == '"')
                {
                    if (!TryReadJsonString(json, ref index, out _))
                        return false;
                    continue;
                }

                if (currentChar == '{' || currentChar == '[')
                {
                    depth++;
                }
                else if (currentChar == '}' || currentChar == ']')
                {
                    depth--;
                    if (depth == 0)
                    {
                        index++;
                        return true;
                    }
                }

                index++;
            }

            return false;
        }
    }

    /// <summary>
    /// コンテキスト編集モードの下書き・版（revision）・保存中・衝突・タブ非表示時の保持を管理する純粋 C# 状態機械。
    /// </summary>
    public sealed class ContextEditState
    {
        public const string ServerUpdatedNotice = "PC で更新されました。保存すると上書きします";
        public const string ConflictRetryNotice = "もう一度保存すると上書きします";
        public const string DraftResumedNotice = "未保存の編集を再開しました";

        public bool IsEditing { get; private set; }
        public bool HasDraftChanges { get; private set; }
        public bool IsSaving { get; private set; }
        public int BaseRevision { get; private set; }
        public int SessionToken { get; private set; }
        public ContextStateMessage LatestServerState { get; private set; }
        public ContextDocument Draft { get; private set; }

        public ContextDocument GetDisplayedDocument()
        {
            if (IsEditing && Draft != null)
                return Draft;

            if (LatestServerState != null && LatestServerState.Context != null)
                return LatestServerState.Context;

            return new ContextDocument();
        }

        /// <summary>編集を開始する。既に編集中なら true を返す。</summary>
        public bool BeginEdit(bool isConnected)
        {
            if (IsEditing)
                return true;

            if (!isConnected || LatestServerState == null)
                return false;

            IsEditing = true;
            HasDraftChanges = false;
            IsSaving = false;
            SessionToken++;
            BaseRevision = LatestServerState.Revision;
            Draft = LatestServerState.Context != null
                ? LatestServerState.Context.Clone()
                : new ContextDocument();
            return true;
        }

        /// <summary>未変更のまま編集パネルを閉じたときに編集モードを終了する。</summary>
        public void EndEditIfUnmodified()
        {
            if (IsEditing && !HasDraftChanges)
                ResetEdit();
        }

        /// <summary>進行中の音声認識結果が後着しても無視されるよう受付番号を進める。</summary>
        public void InvalidatePendingVoiceResults()
        {
            SessionToken++;
        }

        /// <summary>音声認識結果を下書きへ反映してよいか（保存中・セッション不一致は拒否）。</summary>
        public bool CanApplyVoiceResult(int capturedSessionToken)
        {
            return IsEditing && !IsSaving && Draft != null && capturedSessionToken == SessionToken;
        }

        public void MarkDraftChanged()
        {
            if (IsEditing)
                HasDraftChanges = true;
        }

        /// <summary>保存送信を開始できるか（音声聞き取り・認識中は不可）。</summary>
        public bool CanStartSave(bool isConnected, bool isVoiceBusy)
        {
            return IsEditing && !IsSaving && !isVoiceBusy && Draft != null && isConnected;
        }

        /// <summary>保存送信を開始し、送信後に遅れて届く認識結果を弾くためトークンを進める。</summary>
        public void MarkSaveStarted()
        {
            IsSaving = true;
            SessionToken++;
        }

        public void MarkSaveFailedToSend()
        {
            IsSaving = false;
        }

        /// <summary>サーバーから state を受けたときの遷移。ユーザーへ出す警告文があれば返す。</summary>
        public string OnStateReceived(ContextStateMessage state)
        {
            return OnStateReceived(state, out _);
        }

        /// <summary>
        /// サーバーから state を受けたときの遷移。未変更の下書きを張り替えた場合は draftReplaced=true を返す。
        /// </summary>
        public string OnStateReceived(ContextStateMessage state, out bool draftReplaced)
        {
            draftReplaced = false;
            LatestServerState = state;
            if (state == null || !IsEditing || IsSaving)
                return null;

            if (!HasDraftChanges)
            {
                BaseRevision = state.Revision;
                Draft = state.Context != null ? state.Context.Clone() : new ContextDocument();
                draftReplaced = true;
                return null;
            }

            if (state.Revision != BaseRevision)
            {
                BaseRevision = state.Revision;
                return ServerUpdatedNotice;
            }

            return null;
        }

        /// <summary>saved を受けたときの遷移。</summary>
        public void OnSavedReceived(ContextSavedMessage saved)
        {
            IsSaving = false;
            if (LatestServerState != null && Draft != null && saved != null)
            {
                LatestServerState = new ContextStateMessage(
                    saved.Revision,
                    ContextMessages.ClampDocument(Draft, out _),
                    LatestServerState.Integrating,
                    LatestServerState.Consulting,
                    LatestServerState.Listening,
                    LatestServerState.PendingCount,
                    LatestServerState.LastIntegration);
            }

            ResetEdit();
        }

        /// <summary>conflict を受けたときの遷移。下書きを残し、版を最新へ進める。</summary>
        public string OnConflictReceived(ContextConflictMessage conflict)
        {
            IsSaving = false;
            if (!IsEditing || Draft == null)
                return null;

            if (conflict != null)
                BaseRevision = conflict.Revision;

            return ConflictRetryNotice;
        }

        public void OnErrorOrDisconnect()
        {
            IsSaving = false;
        }

        /// <summary>タブが隠れたとき：未保存の下書きは保持し、未変更なら編集を閉じる。</summary>
        public void OnTabHidden()
        {
            IsSaving = false;
            SessionToken++;
            if (!HasDraftChanges)
                ResetEdit();
        }

        /// <summary>タブ再表示時：保持中の下書きがあれば再開案内を返す。</summary>
        public string OnTabShown()
        {
            return IsEditing && HasDraftChanges ? DraftResumedNotice : null;
        }

        /// <summary>編集モードを完全に終了し、下書きを破棄する。</summary>
        public void ResetEdit()
        {
            IsEditing = false;
            HasDraftChanges = false;
            IsSaving = false;
            SessionToken++;
            Draft = null;
        }
    }
}
