using System;
using System.Text;
using KomariAR.Settings;
using NUnit.Framework;

namespace KomariAR.Tests.Editor
{
    public sealed class ContextMessagesTests
    {
        [Test]
        public void BuildClientMessages_ProduceExpectedSchemaJson()
        {
            Assert.That(ContextMessages.BuildHello(), Is.EqualTo("{\"type\":\"hello\",\"v\":1}"));
            Assert.That(ContextMessages.BuildIntegrate(), Is.EqualTo("{\"type\":\"integrate\"}"));
            Assert.That(ContextMessages.BuildPing(), Is.EqualTo("{\"type\":\"ping\"}"));
        }

        [Test]
        public void TryParse_StateMessage_ParsesAllFiveFieldsAndLastIntegration()
        {
            const string json =
                "{" +
                "\"type\":\"state\"," +
                "\"revision\":7," +
                "\"context\":{" +
                    "\"purpose\":\"PICO 上でコンテキストを確認・編集する\"," +
                    "\"discussion\":\"設定画面のタブ構成を整理した\"," +
                    "\"current_issue\":\"音声入力と競合時の挙動\"," +
                    "\"ideas\":[\"話して足す\",\"一覧の削除\"]," +
                    "\"open_issues\":[\"長文の折り返し確認\"]," +
                    "\"updated_at\":\"2026-12-09T03:34:00Z\"" +
                "}," +
                "\"integrating\":false," +
                "\"consulting\":true," +
                "\"listening\":true," +
                "\"pending_count\":3," +
                "\"last_integration\":{" +
                    "\"time\":\"2026-12-09T03:34:00Z\"," +
                    "\"status\":\"success\"," +
                    "\"elapsed_ms\":1420" +
                "}" +
                "}";

            var ok = ContextMessages.TryParse(json, out var parsed);
            Assert.That(ok, Is.True);
            var state = parsed as ContextStateMessage;
            Assert.That(state, Is.Not.Null);
            Assert.That(state.Revision, Is.EqualTo(7));
            Assert.That(state.Context.Purpose, Is.EqualTo("PICO 上でコンテキストを確認・編集する"));
            Assert.That(state.Context.Discussion, Is.EqualTo("設定画面のタブ構成を整理した"));
            Assert.That(state.Context.CurrentIssue, Is.EqualTo("音声入力と競合時の挙動"));
            Assert.That(state.Context.Ideas, Is.EqualTo(new[] { "話して足す", "一覧の削除" }));
            Assert.That(state.Context.OpenIssues, Is.EqualTo(new[] { "長文の折り返し確認" }));
            Assert.That(state.Context.UpdatedAt, Is.EqualTo("2026-12-09T03:34:00Z"));
            Assert.That(state.Integrating, Is.False);
            Assert.That(state.Consulting, Is.True);
            Assert.That(state.Listening, Is.True);
            Assert.That(state.PendingCount, Is.EqualTo(3));
            Assert.That(state.LastIntegration, Is.Not.Null);
            Assert.That(state.LastIntegration.Time, Is.EqualTo("2026-12-09T03:34:00Z"));
            Assert.That(state.LastIntegration.Status, Is.EqualTo("success"));
            Assert.That(state.LastIntegration.ElapsedMs, Is.EqualTo(1420));
        }

        [Test]
        public void TryParse_StateWithNullLastIntegrationOrNullContext_HandlesSafely()
        {
            const string json =
                "{" +
                "\"type\":\"state\"," +
                "\"revision\":1," +
                "\"context\":{" +
                    "\"purpose\":\"\"," +
                    "\"discussion\":\"\"," +
                    "\"current_issue\":\"\"," +
                    "\"ideas\":[]," +
                    "\"open_issues\":[]," +
                    "\"updated_at\":null" +
                "}," +
                "\"integrating\":false," +
                "\"consulting\":false," +
                "\"listening\":false," +
                "\"pending_count\":0," +
                "\"last_integration\":null" +
                "}";

            Assert.That(ContextMessages.TryParse(json, out var parsed), Is.True);
            var state = parsed as ContextStateMessage;
            Assert.That(state, Is.Not.Null);
            Assert.That(state.LastIntegration, Is.Null);
            Assert.That(state.Context.UpdatedAt, Is.Null);
            Assert.That(state.Context.Ideas, Is.Empty);
            Assert.That(state.Context.OpenIssues, Is.Empty);

            const string nullContextJson =
                "{\"type\":\"state\",\"revision\":2,\"context\":null,\"integrating\":false,\"consulting\":false,\"listening\":false,\"pending_count\":0,\"last_integration\":null}";
            Assert.That(ContextMessages.TryParse(nullContextJson, out var parsedNullCtx), Is.True);
            var nullCtxState = parsedNullCtx as ContextStateMessage;
            Assert.That(nullCtxState, Is.Not.Null);
            Assert.That(nullCtxState.Context.Purpose, Is.EqualTo(string.Empty));
        }

        [Test]
        public void TryParse_KnownControlMessages_ParseCorrectly()
        {
            Assert.That(ContextMessages.TryParse("{\"type\":\"saved\",\"revision\":9}", out var saved), Is.True);
            Assert.That(((ContextSavedMessage)saved).Revision, Is.EqualTo(9));

            Assert.That(ContextMessages.TryParse("{\"type\":\"conflict\",\"revision\":10}", out var conflict), Is.True);
            Assert.That(((ContextConflictMessage)conflict).Revision, Is.EqualTo(10));

            Assert.That(ContextMessages.TryParse("{\"type\":\"integration\",\"status\":\"consulting\"}", out var integration), Is.True);
            Assert.That(((ContextIntegrationMessage)integration).Status, Is.EqualTo("consulting"));

            Assert.That(ContextMessages.TryParse("{\"type\":\"pong\"}", out var pong), Is.True);
            Assert.That(pong, Is.TypeOf<ContextPongMessage>());

            Assert.That(ContextMessages.TryParse("{\"type\":\"error\",\"code\":\"bad_request\"}", out var error), Is.True);
            Assert.That(((ContextErrorMessage)error).Code, Is.EqualTo("bad_request"));
        }

        [Test]
        public void TryParse_UnknownTypeOrMalformedJson_IsIgnored()
        {
            Assert.That(ContextMessages.TryParse("{\"type\":\"unknown_future_event\",\"value\":1}", out var unknown), Is.False);
            Assert.That(unknown, Is.Null);

            Assert.That(ContextMessages.TryParse("{\"foo\":\"bar\"}", out var missingType), Is.False);
            Assert.That(missingType, Is.Null);

            Assert.That(ContextMessages.TryParse("{not valid json", out var broken), Is.False);
            Assert.That(broken, Is.Null);
        }

        [Test]
        public void BuildSave_ClampsLimitsMatchesExactKeysAndHandlesSurrogatePairs()
        {
            var doc = new ContextDocument
            {
                Purpose = new string('あ', 250),
                Discussion = new string('い', 200),
                CurrentIssue = "論点",
            };
            for (var i = 0; i < 10; i++)
                doc.Ideas.Add($"案{i}_" + new string('う', 70));
            doc.OpenIssues.Add("未解決1");

            var clamped = ContextMessages.ClampDocument(doc, out var clampedFlag);
            Assert.That(clampedFlag, Is.True);
            Assert.That(ContextMessages.CountCodePoints(clamped.Purpose), Is.EqualTo(ContextMessages.MaxTextLength));
            Assert.That(ContextMessages.CountCodePoints(clamped.Discussion), Is.EqualTo(ContextMessages.MaxTextLength));
            Assert.That(clamped.Ideas.Count, Is.EqualTo(ContextMessages.MaxListItems));
            Assert.That(ContextMessages.CountCodePoints(clamped.Ideas[0]), Is.EqualTo(ContextMessages.MaxListItemLength));

            var saveJson = ContextMessages.BuildSave(4, doc, out var saveTruncated);
            Assert.That(saveTruncated, Is.True);
            Assert.That(saveJson, Does.Contain("\"type\":\"save\""));
            Assert.That(saveJson, Does.Contain("\"revision\":4"));
            Assert.That(saveJson, Does.Contain("\"purpose\":"));
            Assert.That(saveJson, Does.Contain("\"discussion\":"));
            Assert.That(saveJson, Does.Contain("\"current_issue\":"));
            Assert.That(saveJson, Does.Contain("\"ideas\":"));
            Assert.That(saveJson, Does.Contain("\"open_issues\":"));
            Assert.That(saveJson, Does.Not.Contain("updated_at"));
            Assert.That(Encoding.UTF8.GetByteCount(saveJson), Is.LessThanOrEqualTo(ContextMessages.MaxMessageBytes));

            // サロゲートペア（絵文字）は 1 コードポイントとして数え、分断しない。
            var emojis = "😀😁😂😃😄";
            Assert.That(ContextMessages.CountCodePoints(emojis), Is.EqualTo(5));
            var truncatedEmoji = ContextMessages.TruncateText(emojis, 3, out var emojiTruncated);
            Assert.That(emojiTruncated, Is.True);
            Assert.That(truncatedEmoji, Is.EqualTo("😀😁😂"));

            var appended = ContextMessages.AppendText("既存", "追加", 10, out var appendTruncated);
            Assert.That(appendTruncated, Is.False);
            Assert.That(appended, Is.EqualTo("既存\n追加"));
        }

        [Test]
        public void FormatStatusLine_Responses_AndReconnectBackoff_MatchSpec()
        {
            var jst = TimeZoneInfo.CreateCustomTimeZone("JST", TimeSpan.FromHours(9), "JST", "JST");

            Assert.That(ContextMessages.FormatStatusLine(false, false, null, jst), Is.EqualTo("接続中"));
            Assert.That(
                ContextMessages.FormatStatusLine(false, true, null, jst),
                Is.EqualTo("PC につながりません（ゲートウェイを起動し、USB でつないでください）"));

            var state = new ContextStateMessage(
                2,
                new ContextDocument(),
                integrating: false,
                consulting: true,
                listening: true,
                pendingCount: 3,
                lastIntegration: new ContextIntegrationRecord("2026-12-09T03:34:00Z", "success", 900));

            var line = ContextMessages.FormatStatusLine(true, false, state, jst);
            Assert.That(line, Does.Contain("相談中は整理を保留しています"));
            Assert.That(line, Does.Contain("最後の整理：12:34（成功）"));
            Assert.That(line, Does.Contain("未整理の発言：3 件"));
            Assert.That(line, Does.Contain("独り言を記録中"));

            Assert.That(ContextMessages.FormatIntegrationResponse("started"), Is.Not.Empty);
            Assert.That(ContextMessages.FormatIntegrationResponse("empty"), Is.Not.Empty);
            Assert.That(ContextMessages.FormatIntegrationResponse("consulting"), Is.Not.Empty);
            Assert.That(ContextMessages.FormatIntegrationResponse("integrating"), Is.Not.Empty);
            Assert.That(ContextMessages.FormatIntegrationResponse("backoff"), Is.Not.Empty);
            Assert.That(ContextMessages.FormatIntegrationResponse("unavailable"), Is.Not.Empty);
            Assert.That(ContextMessages.FormatErrorCode("bad_request"), Does.Not.Contain("bad_request"));

            Assert.That(ContextMessages.GetReconnectDelaySeconds(0), Is.EqualTo(1f));
            Assert.That(ContextMessages.GetReconnectDelaySeconds(1), Is.EqualTo(2f));
            Assert.That(ContextMessages.GetReconnectDelaySeconds(2), Is.EqualTo(4f));
            Assert.That(ContextMessages.GetReconnectDelaySeconds(3), Is.EqualTo(8f));
            Assert.That(ContextMessages.GetReconnectDelaySeconds(5), Is.EqualTo(8f));
        }

        [Test]
        public void EditState_BlocksSaveWhileVoiceBusy_AndDropsLateVoiceAfterSaveStarts()
        {
            var edit = new ContextEditState();
            edit.OnStateReceived(CreateState(1, "初期"));
            Assert.That(edit.BeginEdit(isConnected: true), Is.True);

            var tokenBeforeSave = edit.SessionToken;
            Assert.That(edit.CanApplyVoiceResult(tokenBeforeSave), Is.True);
            Assert.That(edit.CanStartSave(isConnected: true, isVoiceBusy: true), Is.False);
            Assert.That(edit.CanStartSave(isConnected: true, isVoiceBusy: false), Is.True);

            edit.Draft.Purpose = "編集済み";
            edit.MarkDraftChanged();
            edit.MarkSaveStarted();

            // 保存送信後に遅れて届いた認識結果は捨てる。
            Assert.That(edit.CanApplyVoiceResult(tokenBeforeSave), Is.False);
            Assert.That(edit.CanStartSave(isConnected: true, isVoiceBusy: false), Is.False);
        }

        [Test]
        public void EditState_RebasesUnmodifiedDraft_AndPreservesModifiedDraftOnUpdateAndConflict()
        {
            var edit = new ContextEditState();
            edit.OnStateReceived(CreateState(1, "版1"));
            Assert.That(edit.BeginEdit(isConnected: true), Is.True);

            // 未変更のまま新しい state が来たら、下書きと版を最新へ張り替える。
            var warning1 = edit.OnStateReceived(CreateState(2, "版2"), out var draftReplaced1);
            Assert.That(warning1, Is.Null);
            Assert.That(draftReplaced1, Is.True);
            Assert.That(edit.BaseRevision, Is.EqualTo(2));
            Assert.That(edit.Draft.Purpose, Is.EqualTo("版2"));

            // 変更後に PC が更新されたら、下書きを残して警告を出し、版を最新へ進める。
            edit.Draft.Purpose = "自分の編集";
            edit.MarkDraftChanged();
            var warning2 = edit.OnStateReceived(CreateState(3, "版3"), out var draftReplaced2);
            Assert.That(warning2, Is.EqualTo(ContextEditState.ServerUpdatedNotice));
            Assert.That(draftReplaced2, Is.False);
            Assert.That(edit.BaseRevision, Is.EqualTo(3));
            Assert.That(edit.Draft.Purpose, Is.EqualTo("自分の編集"));

            // 保存が conflict になったら下書きを残し、版を最新へ進めて再保存を案内する。
            edit.MarkSaveStarted();
            var conflictWarning = edit.OnConflictReceived(new ContextConflictMessage(4));
            Assert.That(conflictWarning, Is.EqualTo(ContextEditState.ConflictRetryNotice));
            Assert.That(edit.IsEditing, Is.True);
            Assert.That(edit.BaseRevision, Is.EqualTo(4));
            Assert.That(edit.Draft.Purpose, Is.EqualTo("自分の編集"));

            // conflict 直後に届く同版の state で警告を上書きしない。
            var followUpWarning = edit.OnStateReceived(CreateState(4, "版4"));
            Assert.That(followUpWarning, Is.Null);
            Assert.That(edit.Draft.Purpose, Is.EqualTo("自分の編集"));
        }

        [Test]
        public void EditState_PreservesModifiedDraftAcrossTabHideAndShow()
        {
            var edit = new ContextEditState();
            edit.OnStateReceived(CreateState(1, "元の内容"));
            Assert.That(edit.BeginEdit(isConnected: true), Is.True);

            // 未変更で隠した場合は編集モードを閉じる。
            edit.OnTabHidden();
            Assert.That(edit.IsEditing, Is.False);
            Assert.That(edit.OnTabShown(), Is.Null);

            // 変更ありで隠した場合は下書きを保持し、再表示で再開できる。
            Assert.That(edit.BeginEdit(isConnected: true), Is.True);
            var tokenBeforeHide = edit.SessionToken;
            edit.Draft.Purpose = "下書き";
            edit.MarkDraftChanged();
            edit.OnTabHidden();

            Assert.That(edit.IsEditing, Is.True);
            Assert.That(edit.HasDraftChanges, Is.True);
            Assert.That(edit.CanApplyVoiceResult(tokenBeforeHide), Is.False);
            Assert.That(edit.OnTabShown(), Is.EqualTo(ContextEditState.DraftResumedNotice));
            Assert.That(edit.GetDisplayedDocument().Purpose, Is.EqualTo("下書き"));
        }

        [Test]
        public void EditState_SavedClampsDisplayedDocument_AndSectionSwitchInvalidatesPendingVoice()
        {
            var edit = new ContextEditState();
            edit.OnStateReceived(CreateState(1, "初期"));
            Assert.That(edit.BeginEdit(isConnected: true), Is.True);

            var tokenBeforeSwitch = edit.SessionToken;
            edit.InvalidatePendingVoiceResults();
            Assert.That(edit.CanApplyVoiceResult(tokenBeforeSwitch), Is.False);

            edit.Draft.Purpose = new string('あ', 250);
            edit.MarkDraftChanged();
            edit.MarkSaveStarted();
            edit.OnSavedReceived(new ContextSavedMessage(2));

            Assert.That(edit.IsEditing, Is.False);
            Assert.That(ContextMessages.CountCodePoints(edit.GetDisplayedDocument().Purpose), Is.EqualTo(ContextMessages.MaxTextLength));
        }

        static ContextStateMessage CreateState(int revision, string purpose)
        {
            var doc = new ContextDocument { Purpose = purpose };
            return new ContextStateMessage(revision, doc, false, false, false, 0, null);
        }
    }
}
