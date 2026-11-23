using System.Globalization;
using System.Text.Encodings.Web;
using System.Text.Json;
using GalA11yForge.Core.Models;
using GalA11yForge.Core.Results;

namespace GalA11yForge.Core.Tuning;

/// <summary>
/// 把 tuning.json 应用到 PatchPlan（v1）。纯函数：返回新 plan（见
/// <see cref="TuningApplication.AppliedPlan"/>），不修改入参。
/// 应用顺序是“先 addHooks、再 dropPoints”：新钩子先拿到确定性 Id（tuning_NNN），
/// 所以 dropPoints 可以按 Id 删掉本次新加的钩子；重复 Target 的校验放在 dropPoints 之后，
/// 这样“先 dropPoints 删旧点、再用相同 Target addHooks”的替换写法也能通过。
/// 校验规则见 docs/iteration/06-0.2.87-design.md §3；完整 HookTargetParser 解析由
/// CLI/生成阶段负责（Core 不引用 Forge.Generators），这里只做契约要求的结构校验。
/// </summary>
public static class TuningApplier
{
    /// <summary>addHooks 生成的补丁点描述前缀；生成器从这里解析文本参数，不要改格式。</summary>
    public const string CecilSignaturePrefix = "tuning.json 指定。完整签名（Cecil）：";

    /// <summary>分析器/plan 里描述补丁点时，签名前的标记（不带 tuning 前缀）。</summary>
    public const string CecilSignatureMarker = "完整签名（Cecil）：";

    /// <summary>
    /// 剥离可选的程序集前缀：<c>[Assembly-CSharp.dll] </c>。只用于签名比较与错误展示，
    /// 不改变 tuning.json 里保存的原文；没有前缀时原样 trim 返回。
    /// </summary>
    public static string StripAssemblyPrefix(string? signature)
    {
        if (string.IsNullOrWhiteSpace(signature))
        {
            return string.Empty;
        }

        var value = signature.Trim();
        if (value.StartsWith('['))
        {
            var close = value.IndexOf(']');
            if (close >= 0)
            {
                value = value[(close + 1)..].Trim();
            }
        }

        return value;
    }

    /// <summary>
    /// 从 plan 补丁点 description 或 analysis 证据文本里提取第一个纯 Cecil 签名
    /// （形如 <c>System.Void Namespace.Type::Method(params)</c>）：跳过
    /// 「完整签名（Cecil）：」「签名：」前缀、可选程序集前缀，以及签名之后的
    /// 「依据：」「类型文本字段：」等散文。找不到返回空串。
    /// </summary>
    public static string ExtractCecilSignature(string? text)
    {
        if (string.IsNullOrWhiteSpace(text))
        {
            return string.Empty;
        }

        var value = text.Trim();
        var markerIndex = value.IndexOf(CecilSignatureMarker, StringComparison.Ordinal);
        if (markerIndex >= 0)
        {
            value = value[(markerIndex + CecilSignatureMarker.Length)..].Trim();
        }
        else if (value.StartsWith("签名：", StringComparison.Ordinal))
        {
            value = value["签名：".Length..].Trim();
        }

        value = StripAssemblyPrefix(value);
        if (value.Length == 0)
        {
            return string.Empty;
        }

        var open = value.IndexOf('(');
        var close = open >= 0 ? value.IndexOf(')', open) : -1;
        if (open <= 0 || close <= open)
        {
            return string.Empty;
        }

        // 从 '(' 向左回退：先取「类型::方法」token，再取返回类型 token；
        // 这样即使前面残留「分析证据：」之类散文，也只截到纯签名起点。
        var cursor = open - 1;
        while (cursor >= 0 && char.IsWhiteSpace(value[cursor]))
        {
            cursor--;
        }

        var methodTokenEnd = cursor + 1;
        while (cursor >= 0 && IsSignatureTokenChar(value[cursor], allowColon: true))
        {
            cursor--;
        }

        var methodToken = value[(cursor + 1)..methodTokenEnd];
        if (methodToken.Length == 0 || !methodToken.Contains(':', StringComparison.Ordinal))
        {
            return string.Empty;
        }

        while (cursor >= 0 && char.IsWhiteSpace(value[cursor]))
        {
            cursor--;
        }

        var returnTypeEnd = cursor + 1;
        while (cursor >= 0 && IsSignatureTokenChar(value[cursor], allowColon: false))
        {
            cursor--;
        }

        var returnType = value[(cursor + 1)..returnTypeEnd];
        if (returnType.Length == 0)
        {
            return string.Empty;
        }

        return value[(cursor + 1)..(close + 1)].Trim();
    }

    private static bool IsSignatureTokenChar(char ch, bool allowColon)
        => char.IsLetterOrDigit(ch)
           || ch is '_' or '.' or '`' or '+' or '/' or '<' or '>' or '[' or ']' or ','
           || (allowColon && ch == ':');

    private const string TuningFileName = "tuning.json";

    private const string HookExample =
        "{\"addHooks\":[{\"target\":\"Game.Text:SetText\","
        + "\"signature\":\"System.Void Game.Text:SetText(System.String text)\"}]}";

    private static readonly JsonSerializerOptions ExampleJsonOptions = new()
    {
        Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
    };

    /// <summary>
    /// 应用 tuning.json 到 plan。
    /// <paramref name="knownMethodTargets"/> 非 null 时启用“存在性校验”：addHooks 的 target 必须出现在
    /// 分析结果发现过的方法里（或 plan 现有的补丁点里），否则报 E_PROFILE_INVALID，避免填一个不存在的方法
    /// 后 plan/build 全报成功、运行期却静默跳过（假成功）。
    /// <paramref name="knownMethodSignatures"/>（target→完整 Cecil 签名）非 null 时启用“签名校验”：
    /// addHooks 的签名参数表必须与分析/plan 证据一致，避免照抄空参数签名后生成 skeleton 假成功。
    /// <paramref name="allowMissingTargets"/> 为 true 时允许缺失，但会写 warning 并把该点标成“存在性未校验”。
    /// </summary>
    public static ForgeResult<TuningApplication> Apply(
        PatchPlan plan,
        TuningDocument tuning,
        string slug,
        IReadOnlyCollection<string>? knownMethodTargets = null,
        bool allowMissingTargets = false,
        IReadOnlyDictionary<string, string>? knownMethodSignatures = null)
    {
        ArgumentNullException.ThrowIfNull(plan);
        ArgumentNullException.ThrowIfNull(tuning);

        var sourcePath = SourcePathFor(slug);
        var warnings = new List<string>();

        if (tuning.SchemaVersion != 1)
        {
            return Invalid(
                sourcePath,
                "schemaVersion",
                $"只支持 1，当前为 {tuning.SchemaVersion}",
                "{\"schemaVersion\":1}");
        }

        var addHooks = tuning.AddHooks ?? new List<TuningHook>();
        var dropPoints = tuning.DropPoints ?? new List<string>();
        var originalPoints = (plan.PatchPoints ?? new List<PatchPoint>()).Where(p => p is not null).ToList();
        var originalHookCount = originalPoints.Count(p => p.Kind == PatchPointKind.Hook);

        // 存在性校验的“已知方法集”：分析结果发现的方法（调用方传入）+ plan 里现有的补丁点。
        // plan 里的 target 永远参与“大小写一致性”校验（运行期 MethodResolver 用 Ordinal）。
        var knownTargets = new List<string>();
        knownTargets.AddRange(originalPoints
            .Select(p => p.Target)
            .Where(t => !string.IsNullOrWhiteSpace(t))!);
        if (knownMethodTargets is not null)
        {
            knownTargets.AddRange(knownMethodTargets.Where(t => !string.IsNullOrWhiteSpace(t)));
        }

        // 签名校验的“已知签名表”：分析证据（调用方传入）+ plan 补丁点描述里的“完整签名（Cecil）”。
        var knownSignatures = new Dictionary<string, string>(StringComparer.Ordinal);
        if (knownMethodSignatures is not null)
        {
            foreach (var pair in knownMethodSignatures)
            {
                if (string.IsNullOrWhiteSpace(pair.Key) || string.IsNullOrWhiteSpace(pair.Value))
                {
                    continue;
                }

                knownSignatures[NormalizeTargetForCompare(pair.Key)] = NormalizeKnownSignature(pair.Value);
            }
        }

        foreach (var point in originalPoints)
        {
            var pointTarget = point.Target;
            if (string.IsNullOrWhiteSpace(pointTarget))
            {
                continue;
            }

            var description = point.Description ?? string.Empty;
            var marker = description.IndexOf(CecilSignatureMarker, StringComparison.Ordinal);
            if (marker < 0)
            {
                continue;
            }

            var signature = ExtractCecilSignature(description);
            if (signature.Length > 0)
            {
                knownSignatures[NormalizeTargetForCompare(pointTarget)] = signature;
            }
        }

        var existenceUnverified = new HashSet<int>();

        // 1) addHooks 结构与签名校验（先只做单条校验；重复 Target 放到 dropPoints 之后判断）。
        for (var i = 0; i < addHooks.Count; i++)
        {
            var hook = addHooks[i];
            var field = $"addHooks[{i}]";
            if (hook is null)
            {
                return Invalid(sourcePath, field, "不能为 null", BuildPasteableHookExample(null, knownTargets, knownSignatures, originalPoints));
            }

            var target = hook.Target ?? string.Empty;
            if (string.IsNullOrWhiteSpace(target))
            {
                return Invalid(sourcePath, $"{field}.target", "不能为空", BuildPasteableHookExample(null, knownTargets, knownSignatures, originalPoints));
            }

            if (target.Any(char.IsWhiteSpace))
            {
                return Invalid(
                    sourcePath,
                    $"{field}.target",
                    "不能包含空白字符（不要写 \"Assembly-CSharp.dll!/\" 之类前缀）",
                    BuildPasteableHookExample(null, knownTargets, knownSignatures, originalPoints));
            }

            if (target.Contains("..", StringComparison.Ordinal))
            {
                return Invalid(sourcePath, $"{field}.target", "不能包含 ..", BuildPasteableHookExample(null, knownTargets, knownSignatures, originalPoints));
            }

            if (!target.Contains(':'))
            {
                return Invalid(
                    sourcePath,
                    $"{field}.target",
                    "必须写成「类型:方法」（也接受 类型::方法），例如 Game.Text:SetText",
                    BuildPasteableHookExample(null, knownTargets, knownSignatures, originalPoints));
            }

            var signature = hook.Signature ?? string.Empty;
            if (string.IsNullOrWhiteSpace(signature))
            {
                return Invalid(sourcePath, $"{field}.signature", "不能为空", BuildPasteableHookExample(null, knownTargets, knownSignatures, originalPoints));
            }

            // 签名可能带可选程序集前缀（[Assembly-CSharp.dll]）；比较与展示只认纯 Cecil 签名。
            var pureSignature = StripAssemblyPrefix(signature);
            var open = pureSignature.IndexOf('(');
            var close = open >= 0 ? pureSignature.IndexOf(')', open) : -1;
            if (open <= 0 || close <= open)
            {
                return Invalid(
                    sourcePath,
                    $"{field}.signature",
                    "必须是含参数括号的完整签名，例如 System.Void Game.Text:SetText(System.String text)",
                    BuildPasteableHookExample(null, knownTargets, knownSignatures, originalPoints));
            }

            var signatureTrailing = pureSignature[(close + 1)..];
            if (!string.IsNullOrWhiteSpace(signatureTrailing))
            {
                return Invalid(
                    sourcePath,
                    $"{field}.signature",
                    $"参数右括号 ) 之后只允许空白，检测到多余内容「{TruncateForMessage(signatureTrailing)}」；"
                    + "签名只能是纯 Cecil 签名，例如 System.Void Game.Text:SetText(System.String text)",
                    BuildPasteableHookExample(null, knownTargets, knownSignatures, originalPoints));
            }

            var signatureHead = pureSignature[..open].Trim();
            if (signatureHead.Length == 0
                || !signatureHead.Contains(':', StringComparison.Ordinal)
                || signatureHead.Contains(')', StringComparison.Ordinal)
                || signatureHead.Contains('(', StringComparison.Ordinal))
            {
                return Invalid(
                    sourcePath,
                    $"{field}.signature",
                    "参数括号前必须是「返回类型 类型:方法」，例如 System.Void Game.Text:SetText(...)",
                    BuildPasteableHookExample(null, knownTargets, knownSignatures, originalPoints));
            }

            // 大小写一致性：plan/分析证据里的真实写法必须一致；运行期 MethodResolver 用 Ordinal，
            // 写成小写会让 plan/generate/build 全成功、运行期永远挂不上（假成功）。
            var exactKnown = knownTargets.FirstOrDefault(known => TargetsEqual(known, target));
            var normalizedTargetForCase = NormalizeTargetForCompare(target);
            if (exactKnown is null && normalizedTargetForCase.Length > 0)
            {
                var caseKnown = knownTargets.FirstOrDefault(known =>
                    string.Equals(
                        NormalizeTargetForCompare(known),
                        normalizedTargetForCase,
                        StringComparison.OrdinalIgnoreCase));
                if (caseKnown is not null)
                {
                    var canonical = NormalizeTargetForCompare(caseKnown);
                    return Invalid(
                        sourcePath,
                        $"{field}.target",
                        $"大小写与分析/plan 证据不一致：真实写法是「{canonical}」；运行期 MethodResolver 区分大小写，"
                        + $"写「{target}」会永远挂不上，请改成真实大小写。",
                        BuildPasteableHookExample(canonical, knownTargets, knownSignatures, originalPoints));
                }
            }

            if (knownMethodTargets is null)
            {
                continue;
            }

            // 存在性校验：不允许“凭猜测写一个不存在的方法”后全链路报成功。
            if (exactKnown is null)
            {
                var message =
                    $"在分析结果里找不到方法「{target}」：addHooks 只能加 analyze 真正发现过的方法，不能凭猜测写方法名。"
                    + $"可用方法（前 8 个）：{AvailableTargets(knownTargets)}";
                if (!allowMissingTargets)
                {
                    return Invalid(
                        sourcePath,
                        $"{field}.target",
                        message + "。如确认方法存在但 analyze 未列出，可加 --allow-missing-hook 显式放行（该点会标成“存在性未校验”，运行期可能被跳过）。",
                        BuildPasteableHookExample(null, knownTargets, knownSignatures, originalPoints));
                }

                existenceUnverified.Add(i);
                warnings.Add(
                    $"{field}.target「{target}」不在分析结果里，已按 --allow-missing-hook 放行（存在性未校验）："
                    + "运行期若解析不到会跳过，请用真机日志确认它真的被挂上。");
            }
            else
            {
                var planPointForTarget = originalPoints.FirstOrDefault(p => TargetsEqual(p.Target, target));
                var hasEvidenceSignature = TryGetKnownSignature(knownSignatures, target, out var evidenceSignature);
                var signatureFixExample = BuildSignatureFixExample(
                    planPointForTarget,
                    target,
                    hasEvidenceSignature ? evidenceSignature : null,
                    pureSignature,
                    knownSignatures,
                    knownTargets,
                    originalPoints);

                var signatureMethod = MethodNameFromSignature(pureSignature);
                var targetMethod = target[(target.LastIndexOf(':') + 1)..].Trim();
                if (signatureMethod.Length > 0
                    && !string.Equals(signatureMethod, targetMethod, StringComparison.OrdinalIgnoreCase))
                {
                    return Invalid(
                        sourcePath,
                        $"{field}.signature",
                        $"签名里的方法名「{signatureMethod}」与 target 的方法名「{targetMethod}」不一致；"
                        + "签名必须来自分析证据（plan.json 补丁点的 signature 字段或 analysis.json 的“完整签名（Cecil）”），不要手改方法名。",
                        signatureFixExample);
                }

                // 签名校验：分析/plan 证据里有完整签名时，参数表必须一致；
                // 否则“空参数签名”会通过 plan/build，生成出只有骨架、不朗读的钩子（假成功）。
                if (hasEvidenceSignature
                    && !SignaturesEquivalent(pureSignature, evidenceSignature))
                {
                    return Invalid(
                        sourcePath,
                        $"{field}.signature",
                        $"签名与分析证据不一致。分析/plan 记录的完整签名是「{evidenceSignature}」；"
                        + "请照抄 plan.json 补丁点的 signature 字段（或 description 里「完整签名（Cecil）：」之后的纯签名），"
                        + "不要用空参数或手改参数表。",
                        signatureFixExample);
                }

                if (knownMethodSignatures is not null
                    && !hasEvidenceSignature)
                {
                    warnings.Add(
                        $"{field}.signature 未能与分析证据核对（分析没有给出该方法的完整签名）；"
                        + "如果参数表不对，生成后会只计数、不朗读，请用真机日志确认。");
                }
            }
        }

        // 2) 先 addHooks：新钩子先拿到确定性 Id（同一 plan+tuning 每次相同），
        //    这样下一步的 dropPoints 也能按 Id 删掉本次新加的 tuning_*。
        var usedIds = new HashSet<string>(
            originalPoints.Select(p => p.Id ?? string.Empty),
            StringComparer.OrdinalIgnoreCase);
        var added = new List<PatchPoint>(addHooks.Count);
        var existenceUnverifiedPointIds = new List<string>();
        var sequence = 1;
        for (var i = 0; i < addHooks.Count; i++)
        {
            var hook = addHooks[i];
            string id;
            do
            {
                id = "tuning_" + sequence.ToString("D3", CultureInfo.InvariantCulture);
                sequence++;
            }
            while (!usedIds.Add(id));

            added.Add(new PatchPoint
            {
                Id = id,
                Kind = PatchPointKind.Hook,
                Target = hook.Target,
                Confidence = existenceUnverified.Contains(i) ? 0.5 : 0.9,
                Description = CecilSignaturePrefix + hook.Signature
                    + (existenceUnverified.Contains(i) ? "（存在性未校验：分析未发现该目标）" : string.Empty),
            });

            if (existenceUnverified.Contains(i))
            {
                // 机器搞不定的部分必须进入人工待办，而不是只在 description 里留一行字：
                // --allow-missing-hook 只是放行，运行期是否真的挂上需要用户/真机日志确认。
                existenceUnverifiedPointIds.Add(id);
            }
        }

        // 3) 合并原 plan 与本次新点，再应用 dropPoints（匹配 Id 或 CandidateId，大小写不敏感）。
        //    顺序很重要：dropPoints 既能删分析阶段的旧点，也能删 addHooks 新加的 tuning_*。
        var combined = new List<PatchPoint>(originalPoints.Count + added.Count);
        combined.AddRange(originalPoints.Select(ClonePoint));
        combined.AddRange(added);

        var dropSet = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        for (var i = 0; i < dropPoints.Count; i++)
        {
            var raw = dropPoints[i];
            if (string.IsNullOrWhiteSpace(raw))
            {
                warnings.Add($"dropPoints[{i}] 为空，已忽略。");
                continue;
            }

            dropSet.Add(raw.Trim());
        }

        foreach (var drop in dropSet)
        {
            if (!combined.Any(p => Matches(p, drop)))
            {
                return Invalid(
                    sourcePath,
                    "dropPoints",
                    $"里的「{drop}」在 plan 和本次 addHooks 里都不存在；可用 id：{AvailableIds(combined)}",
                    BuildDropFixExample(combined, knownSignatures));
            }
        }

        var droppedIds = new List<string>();
        var points = new List<PatchPoint>(combined.Count);
        foreach (var point in combined)
        {
            if (MatchesAny(point, dropSet))
            {
                droppedIds.Add(point.Id);
            }
            else
            {
                points.Add(point);
            }
        }

        // 4) 重复 Target 校验：以应用 dropPoints 后的结果为准，
        //    所以“先 dropPoints 删旧点、后再用相同 Target addHooks”的替换写法也能通过。
        var addedIds = new HashSet<string>(added.Select(p => p.Id), StringComparer.OrdinalIgnoreCase);
        for (var i = 0; i < added.Count; i++)
        {
            var candidate = points.FirstOrDefault(p =>
                string.Equals(p.Id, added[i].Id, StringComparison.OrdinalIgnoreCase));
            if (candidate is null)
            {
                // 本次新点被 dropPoints 删掉了，不再参与重复校验。
                continue;
            }

            var duplicate = points.FirstOrDefault(p =>
                !string.Equals(p.Id, candidate.Id, StringComparison.OrdinalIgnoreCase)
                && TargetsEqual(p.Target, candidate.Target));
            if (duplicate is null)
            {
                continue;
            }

            if (addedIds.Contains(duplicate.Id ?? string.Empty))
            {
                // 指向"后出现的那个重复条目"，用户删掉它即可。
                var duplicateIndex = added.FindIndex(p =>
                    string.Equals(p.Id, duplicate.Id, StringComparison.OrdinalIgnoreCase));
                if (duplicateIndex < 0)
                {
                    duplicateIndex = i;
                }

                return Invalid(
                    sourcePath,
                    $"addHooks[{duplicateIndex}].target",
                    $"与 addHooks 里另一个钩子的 Target 重复（{candidate.Target}）"
                    + "；同一个 Target 只能有一个 addHooks 条目，删掉重复项即可",
                    BuildPasteableHookExample(candidate.Target, knownTargets, knownSignatures, originalPoints));
            }

            return Invalid(
                sourcePath,
                $"addHooks[{i}].target",
                $"与 plan 中还有的补丁点 Target 重复（{duplicate.Id}：{candidate.Target}）"
                + "；如果要替换它，先用 dropPoints 删掉该补丁点，再用相同 Target addHooks",
                BuildDropAndAddExample(
                    duplicate.Id,
                    candidate.Target,
                    NormalizeKnownSignature(addHooks[i].Signature)));
        }

        var finalHookCount = points.Count(p => p.Kind == PatchPointKind.Hook);
        if (originalHookCount > 0 && finalHookCount == 0)
        {
            var firstHook = originalPoints.FirstOrDefault(p => p.Kind == PatchPointKind.Hook);
            return Invalid(
                sourcePath,
                "dropPoints",
                "tuning 把钩子全删了，生成器没有可生成内容；至少保留一个钩子，或把 dropPoints 改成只删不需要的补丁点"
                + "（想换朗读点：先 dropPoints 删掉旧点，再用相同 Target addHooks）",
                firstHook is null
                    ? string.Empty
                    : BuildPasteableHookExample(firstHook.Target, knownTargets, knownSignatures, originalPoints));
        }

        // 5) mainHook：PointId 优先；没命中时列出可用补丁点，方便用户直接改 tuning.json。
        string? mainHookPointId = null;
        if (tuning.MainHook is not null)
        {
            var pointId = tuning.MainHook.PointId?.Trim();
            var target = tuning.MainHook.Target?.Trim();
            if (string.IsNullOrEmpty(pointId) && string.IsNullOrEmpty(target))
            {
                return Invalid(
                    sourcePath,
                    "mainHook",
                    "必须至少填 pointId 或 target 之一",
                    BuildMainHookExample(points));
            }

            PatchPoint? hit;
            string mainHookField;
            if (!string.IsNullOrEmpty(pointId))
            {
                mainHookField = "mainHook.pointId";
                hit = points.FirstOrDefault(p => string.Equals(p.Id, pointId, StringComparison.OrdinalIgnoreCase));
            }
            else
            {
                mainHookField = "mainHook.target";
                hit = points.FirstOrDefault(p => TargetsEqual(p.Target, target));
                if (hit is null && !string.IsNullOrWhiteSpace(target))
                {
                    var normalizedMainTarget = NormalizeTargetForCompare(target);
                    var caseHit = points.FirstOrDefault(p => string.Equals(
                        NormalizeTargetForCompare(p.Target),
                        normalizedMainTarget,
                        StringComparison.OrdinalIgnoreCase));
                    if (caseHit is not null)
                    {
                        return Invalid(
                            sourcePath,
                            mainHookField,
                            $"大小写与 plan 证据不一致：真实写法是「{NormalizeTargetForCompare(caseHit.Target)}」；"
                            + "运行期 MethodResolver 区分大小写，mainHook 也必须用真实大小写。",
                            BuildMainHookExample(points));
                    }
                }
            }

            if (hit is null)
            {
                var requested = !string.IsNullOrEmpty(pointId) ? pointId : target;
                return Invalid(
                    sourcePath,
                    mainHookField,
                    $"在 plan 中找不到补丁点「{requested}」；可用：{AvailablePoints(points)}",
                    BuildMainHookExample(points));
            }

            foreach (var point in points)
            {
                point.IsPrimary = false;
            }

            hit.IsPrimary = true;
            mainHookPointId = hit.Id;

            // 主朗读点如果只有“没有文本参数”的钩子，生成物会全部停在缓冲、没有 SpeechGate.Say，
            // 只能靠 0.3s 轮询兜底——明确告警，避免用户以为直读已生效。
            var hitDescription = hit.Description ?? string.Empty;
            if (hitDescription.Contains(CecilSignatureMarker, StringComparison.Ordinal))
            {
                var hitSignature = ExtractCecilSignature(hitDescription);
                if (hitSignature.Length > 0
                    && !hitSignature.Contains("System.String", StringComparison.Ordinal))
                {
                    warnings.Add(
                        $"mainHook 指向的补丁点「{hit.Id}」没有 string 形参（只有实例字段/选项等证据）；"
                        + "如果生成器只能把它做成“缓冲后再读”，直读可能不生效、只剩轮询兜底，"
                        + "建议换成带 text 参数的钩子（例如 hook-001）。");
                }
            }
        }

        var appliedPlan = ClonePlan(plan, points);
        foreach (var unverifiedId in existenceUnverifiedPointIds)
        {
            var point = points.FirstOrDefault(p =>
                string.Equals(p.Id, unverifiedId, StringComparison.OrdinalIgnoreCase));
            appliedPlan.ManualTodo.Add(new ManualTodoItem
            {
                Id = "manual-" + unverifiedId,
                Title = $"运行期确认钩子「{unverifiedId}」真的挂上",
                Detail = "tuning.json 用 --allow-missing-hook 放行了一个 analyze 没有发现的目标："
                    + $"{point?.Target ?? "（目标缺失）"}。生成/安装后看语音日志里是否出现「[Hook] 已挂载」；"
                    + "如果一直没挂上，把 addHooks 的 target/signature 改成 plan.json 里真实存在的补丁点，或删掉该条。",
                Blocking = false,
            });
        }

        var application = new TuningApplication
        {
            SourcePath = sourcePath,
            MainHookPointId = mainHookPointId,
            AddedPointIds = added
                .Where(p => points.Any(q => string.Equals(q.Id, p.Id, StringComparison.OrdinalIgnoreCase)))
                .Select(p => p.Id)
                .ToList(),
            DroppedPointIds = droppedIds,
            Warnings = warnings,
            AppliedPlan = appliedPlan,
        };

        return ForgeResult<TuningApplication>.Success(application);
    }

    private static string BuildDropExample(string? pointId)
        => string.IsNullOrWhiteSpace(pointId)
            ? string.Empty
            : "{\"dropPoints\":[" + JsonSerializer.Serialize(pointId, ExampleJsonOptions) + "]}";

    private static string BuildDropAndAddExample(string? pointId, string? target, string? signature)
    {
        if (string.IsNullOrWhiteSpace(pointId))
        {
            return string.Empty;
        }

        var normalizedTarget = NormalizeTargetForCompare(target);
        var pureSignature = StripAssemblyPrefix(signature);
        if (normalizedTarget.Length == 0 || pureSignature.Length == 0)
        {
            return string.Empty;
        }

        var drop = JsonSerializer.Serialize(pointId, ExampleJsonOptions);
        var targetJson = JsonSerializer.Serialize(normalizedTarget, ExampleJsonOptions);
        var signatureJson = JsonSerializer.Serialize(pureSignature, ExampleJsonOptions);
        return "{\"dropPoints\":[" + drop + "],\"addHooks\":[{\"target\":" + targetJson
            + ",\"signature\":" + signatureJson + "}]}";
    }

    /// <summary>
    /// dropPoints 写错时的“修正示例”：必须是原样粘贴就能通过的完整 tuning JSON。
    /// 如果示例删掉的是 plan 里唯一的钩子，改成“drop 该钩子 + 用相同 Target addHooks”，
    /// 否则照抄示例会立刻撞上“钩子全删光”。
    /// </summary>
    private static string BuildDropFixExample(
        IReadOnlyList<PatchPoint> points,
        IReadOnlyDictionary<string, string> knownSignatures)
    {
        var first = points.FirstOrDefault(p => !string.IsNullOrWhiteSpace(p.Id));
        if (first is null)
        {
            return string.Empty;
        }

        var hookCount = points.Count(p => p.Kind == PatchPointKind.Hook);
        if (first.Kind != PatchPointKind.Hook || hookCount > 1)
        {
            return BuildDropExample(first.Id);
        }

        var signature = TryGetKnownSignature(knownSignatures, first.Target, out var evidence)
            ? evidence
            : BuildPlaceholderSignature(first.Target);
        return BuildDropAndAddExample(first.Id, first.Target, signature);
    }

    private static string BuildSignatureFixExample(
        PatchPoint? planPoint,
        string target,
        string? evidenceSignature,
        string fallbackSignature,
        IReadOnlyDictionary<string, string> knownSignatures,
        IReadOnlyList<string> knownTargets,
        IReadOnlyList<PatchPoint> originalPoints)
    {
        if (planPoint is null)
        {
            return BuildPasteableHookExample(target, knownTargets, knownSignatures, originalPoints);
        }

        // 同一个 Target 在 plan 里已有点：示例必须带上 dropPoints，否则照抄会立刻撞“重复 Target”。
        var signature = NormalizeKnownSignature(evidenceSignature);
        if (signature.Length == 0)
        {
            signature = NormalizeKnownSignature(fallbackSignature);
        }

        if (signature.Length == 0)
        {
            signature = BuildPlaceholderSignature(target);
        }

        return BuildDropAndAddExample(planPoint.Id, target, signature);
    }

    private static string BuildMainHookExample(IReadOnlyList<PatchPoint> points)
    {
        var first = points.FirstOrDefault(p => !string.IsNullOrWhiteSpace(p.Id));
        return first is null
            ? string.Empty
            : "{\"mainHook\":{\"pointId\":" + JsonSerializer.Serialize(first.Id, ExampleJsonOptions) + "}}";
    }

    /// <summary>
    /// Target 比较归一化：去掉真实 plan 里常见的程序集前缀
    /// （如 <c>Assembly-CSharp.dll!/UIText:PushButton</c> 或 <c>[Assembly-CSharp.dll] UIText:PushButton</c>），
    /// 只比较「类型:方法」本体；比较方调用 <see cref="TargetsEqual"/>（Ordinal，大小写必须与证据一致，
    /// 因为生成工程的 MethodResolver 用 Ordinal 解析）。
    /// </summary>
    private static string NormalizeTargetForCompare(string? target)
    {
        if (string.IsNullOrWhiteSpace(target))
        {
            return string.Empty;
        }

        var value = target.Trim();
        var separator = value.LastIndexOf("!/", StringComparison.Ordinal);
        if (separator >= 0)
        {
            value = value[(separator + 2)..].Trim();
        }

        if (value.StartsWith('['))
        {
            var close = value.IndexOf(']');
            if (close >= 0)
            {
                value = value[(close + 1)..].Trim();
            }
        }

        // 统一写法：tuning 与示例用单冒号 `Type:Method`；Cecil 描述里可能是 `Type::Method`。
        return value.Replace("::", ":", StringComparison.Ordinal);
    }

    private static bool TargetsEqual(string? left, string? right)
    {
        var normalizedLeft = NormalizeTargetForCompare(left);
        var normalizedRight = NormalizeTargetForCompare(right);
        return normalizedLeft.Length > 0
            && normalizedRight.Length > 0
            && string.Equals(normalizedLeft, normalizedRight, StringComparison.Ordinal);
    }

    private static string SourcePathFor(string? slug)
        => string.IsNullOrWhiteSpace(slug)
            ? TuningFileName
            : $"games/{slug.Trim().Replace('\\', '/')}/{TuningFileName}";

    private static bool Matches(PatchPoint point, string drop)
        => string.Equals(point.Id, drop, StringComparison.OrdinalIgnoreCase)
           || (!string.IsNullOrWhiteSpace(point.CandidateId)
               && string.Equals(point.CandidateId, drop, StringComparison.OrdinalIgnoreCase));

    private static bool MatchesAny(PatchPoint point, HashSet<string> drops)
        => drops.Contains(point.Id ?? string.Empty)
           || (!string.IsNullOrWhiteSpace(point.CandidateId) && drops.Contains(point.CandidateId));

    private static string AvailableIds(IReadOnlyList<PatchPoint> points)
    {
        if (points.Count == 0)
        {
            return "（plan 里没有补丁点）";
        }

        var ids = points.Take(8).Select(p => p.Id ?? string.Empty);
        return string.Join("、", ids) + (points.Count > 8 ? " 等" : string.Empty);
    }

    private static string AvailablePoints(IReadOnlyList<PatchPoint> points)
    {
        if (points.Count == 0)
        {
            return "（plan 里没有补丁点）";
        }

        var items = points.Take(8).Select(p => $"{p.Id}（{p.Target}）");
        return string.Join("；", items) + (points.Count > 8 ? " 等" : string.Empty);
    }

    private static string AvailableTargets(IReadOnlyList<string> targets)
    {
        if (targets.Count == 0)
        {
            return "（分析没有列出可用方法：请先确认 analyze 有候选，或把 analysis.json 反馈给开发者）";
        }

        var items = targets
            .Where(t => !string.IsNullOrWhiteSpace(t))
            .Take(8)
            .Select(t => NormalizeTargetForCompare(t));
        return string.Join("、", items) + (targets.Count > 8 ? " 等" : string.Empty);
    }

    /// <summary>
    /// 生成一个“原样粘贴就能通过”的 addHooks 修正示例：
    /// 示例 target 若在 plan 里已有点（重复 Target 检查会拦），自动带上 dropPoints:[该点 Id]；
    /// 签名优先用分析/plan 证据里的完整签名，没有证据时给占位参数表。
    /// 找不到可用目标时返回空串（调用方不输出示例）。
    /// </summary>
    private static string BuildPasteableHookExample(
        string? preferredTarget,
        IReadOnlyList<string> knownTargets,
        IReadOnlyDictionary<string, string> knownSignatures,
        IReadOnlyList<PatchPoint> originalPoints)
    {
        var target = PickExampleTarget(preferredTarget, knownTargets, knownSignatures, originalPoints);
        if (target is null)
        {
            return string.Empty;
        }

        var signature = BuildExampleSignature(target, knownSignatures);
        if (signature.Length == 0)
        {
            return string.Empty;
        }

        var planPoint = originalPoints.FirstOrDefault(p => TargetsEqual(p.Target, target));
        if (planPoint is not null && !string.IsNullOrWhiteSpace(planPoint.Id))
        {
            return BuildDropAndAddExample(planPoint.Id, target, signature);
        }

        return BuildHookExampleJson(target, signature);
    }

    private static string? PickExampleTarget(
        string? preferredTarget,
        IReadOnlyList<string> knownTargets,
        IReadOnlyDictionary<string, string> knownSignatures,
        IReadOnlyList<PatchPoint> originalPoints)
    {
        var preferred = NormalizeExampleTarget(preferredTarget);
        if (preferred is not null
            && IsKnownExampleTarget(preferred, knownTargets, knownSignatures, originalPoints))
        {
            return preferred;
        }

        // 优先选有真实证据签名的目标：示例照抄即可通过签名校验。
        foreach (var pair in knownSignatures)
        {
            var candidate = NormalizeExampleTarget(pair.Key);
            if (candidate is not null)
            {
                return candidate;
            }
        }

        foreach (var raw in knownTargets)
        {
            var candidate = NormalizeExampleTarget(raw);
            if (candidate is not null)
            {
                return candidate;
            }
        }

        return null;
    }

    private static bool IsKnownExampleTarget(
        string target,
        IReadOnlyList<string> knownTargets,
        IReadOnlyDictionary<string, string> knownSignatures,
        IReadOnlyList<PatchPoint> originalPoints)
        => originalPoints.Any(p => TargetsEqual(p.Target, target))
           || knownTargets.Any(known => TargetsEqual(known, target))
           || knownSignatures.Keys.Any(known => TargetsEqual(known, target));

    /// <summary>示例里的 target 必须是「类型:方法」，且不含空白/`..`（否则原样粘贴仍会被同类校验拦住）。</summary>
    private static string? NormalizeExampleTarget(string? raw)
    {
        if (string.IsNullOrWhiteSpace(raw)
            || raw.Any(char.IsWhiteSpace)
            || raw.Contains("..", StringComparison.Ordinal)
            || !raw.Contains(':', StringComparison.Ordinal))
        {
            return null;
        }

        var normalized = NormalizeTargetForCompare(raw);
        var separator = normalized.LastIndexOf(':');
        if (separator <= 0 || separator + 1 >= normalized.Length)
        {
            return null;
        }

        return normalized;
    }

    private static string BuildExampleSignature(
        string target,
        IReadOnlyDictionary<string, string> knownSignatures)
        => TryGetKnownSignature(knownSignatures, target, out var evidence)
            ? NormalizeKnownSignature(evidence)
            : BuildPlaceholderSignature(target);

    private static string BuildPlaceholderSignature(string target)
    {
        var normalized = NormalizeTargetForCompare(target);
        var separator = normalized.LastIndexOf(':');
        if (separator <= 0 || separator + 1 >= normalized.Length)
        {
            return string.Empty;
        }

        var type = normalized[..separator];
        var method = normalized[(separator + 1)..];
        return $"System.Void {type}::{method}(<从 analyze 输出复制完整参数表>)";
    }

    /// <summary>把外部传入的签名归一成纯签名：优先提取第一个 Cecil 签名，提取不到则只剥离程序集前缀。</summary>
    private static string NormalizeKnownSignature(string? raw)
    {
        var extracted = ExtractCecilSignature(raw);
        return extracted.Length > 0 ? extracted : StripAssemblyPrefix(raw);
    }

    private static string TruncateForMessage(string value, int maxLength = 40)
    {
        var trimmed = value.Trim();
        return trimmed.Length <= maxLength ? trimmed : trimmed[..maxLength] + "…";
    }

    private static string BuildHookExampleJson(string target, string signature)
    {
        var normalized = NormalizeTargetForCompare(target);
        var pureSignature = StripAssemblyPrefix(signature);
        return "{\"addHooks\":[{\"target\":" + JsonSerializer.Serialize(normalized, ExampleJsonOptions)
            + ",\"signature\":" + JsonSerializer.Serialize(pureSignature, ExampleJsonOptions) + "}]}";
    }

    private static bool TryGetKnownSignature(
        IReadOnlyDictionary<string, string>? knownSignatures,
        string target,
        out string signature)
    {
        signature = string.Empty;
        if (knownSignatures is null || knownSignatures.Count == 0)
        {
            return false;
        }

        var normalized = NormalizeTargetForCompare(target);
        if (knownSignatures.TryGetValue(normalized, out var exact) && !string.IsNullOrWhiteSpace(exact))
        {
            signature = exact.Trim();
            return true;
        }

        foreach (var pair in knownSignatures)
        {
            if (TargetsEqual(pair.Key, target) && !string.IsNullOrWhiteSpace(pair.Value))
            {
                signature = pair.Value.Trim();
                return true;
            }
        }

        return false;
    }

    /// <summary>
    /// 比较用户签名与分析证据是否描述同一个方法（返回类型 + 类型::方法 + 参数类型表，忽略参数名与空白）。
    /// 两边都剥离可选程序集前缀（如 <c>[Assembly-CSharp.dll] </c>），tuning 写裸签名也能通过。
    /// </summary>
    private static bool SignaturesEquivalent(string userSignature, string evidenceSignature)
    {
        var left = SplitSignature(userSignature);
        var right = SplitSignature(evidenceSignature);
        if (left is null || right is null)
        {
            return string.Equals(
                StripAssemblyPrefix(userSignature).Replace(" ", string.Empty, StringComparison.Ordinal),
                StripAssemblyPrefix(evidenceSignature).Replace(" ", string.Empty, StringComparison.Ordinal),
                StringComparison.OrdinalIgnoreCase);
        }

        if (!string.Equals(left.Value.Head, right.Value.Head, StringComparison.OrdinalIgnoreCase))
        {
            return false;
        }

        if (left.Value.Parameters.Count != right.Value.Parameters.Count)
        {
            return false;
        }

        for (var i = 0; i < left.Value.Parameters.Count; i++)
        {
            if (!string.Equals(
                    ParameterTypeName(left.Value.Parameters[i]),
                    ParameterTypeName(right.Value.Parameters[i]),
                    StringComparison.OrdinalIgnoreCase))
            {
                return false;
            }
        }

        return true;
    }

    private static (string Head, List<string> Parameters)? SplitSignature(string signature)
    {
        signature = StripAssemblyPrefix(signature);
        var open = signature.IndexOf('(', StringComparison.Ordinal);
        var close = signature.LastIndexOf(')');
        if (open <= 0 || close <= open)
        {
            return null;
        }

        var head = signature[..open].Trim().Replace(" ", string.Empty, StringComparison.Ordinal);
        var inner = signature[(open + 1)..close].Trim();
        var parameters = new List<string>();
        if (inner.Length == 0)
        {
            return (head, parameters);
        }

        var depth = 0;
        var start = 0;
        for (var i = 0; i < inner.Length; i++)
        {
            var ch = inner[i];
            if (ch is '<' or '[' or '(')
            {
                depth++;
            }
            else if (ch is '>' or ']' or ')')
            {
                depth--;
            }
            else if (ch == ',' && depth == 0)
            {
                parameters.Add(inner[start..i].Trim());
                start = i + 1;
            }
        }

        parameters.Add(inner[start..].Trim());
        return (head, parameters);
    }

    /// <summary>参数类型名：丢掉参数名（最后一个空格后的 token），保留 ref/out 修饰符与类型。</summary>
    private static string ParameterTypeName(string parameter)
    {
        var tokens = parameter.Split(' ', StringSplitOptions.RemoveEmptyEntries);
        var typeOnly = tokens.Length <= 1 ? parameter : string.Join(" ", tokens[..^1]);
        return typeOnly.Replace(" ", string.Empty, StringComparison.Ordinal);
    }

    /// <summary>从「System.Void Type::Method(params)」里取出方法名；取不到返回空串。允许带可选程序集前缀。</summary>
    private static string MethodNameFromSignature(string signature)
    {
        var pure = StripAssemblyPrefix(signature);
        var open = pure.IndexOf('(', StringComparison.Ordinal);
        if (open <= 0)
        {
            return string.Empty;
        }

        var head = pure[..open].Trim();
        var token = head.Split(' ', StringSplitOptions.RemoveEmptyEntries).LastOrDefault() ?? string.Empty;
        var separator = token.LastIndexOf(':');
        return separator >= 0 && separator + 1 < token.Length ? token[(separator + 1)..].Trim() : string.Empty;
    }

    private static PatchPoint ClonePoint(PatchPoint point) => new()
    {
        Id = point.Id,
        Kind = point.Kind,
        Target = point.Target,
        CandidateId = point.CandidateId,
        Confidence = point.Confidence,
        Description = point.Description,
        IsPrimary = point.IsPrimary,
    };

    private static PatchPlan ClonePlan(PatchPlan plan, List<PatchPoint> points) => new()
    {
        SchemaVersion = plan.SchemaVersion,
        GameSlug = plan.GameSlug,
        Route = plan.Route,
        Target = new PlanTarget
        {
            GamePath = plan.Target?.GamePath,
            Engine = plan.Target?.Engine ?? "unknown",
            EngineVersion = plan.Target?.EngineVersion,
            Bitness = plan.Target?.Bitness ?? 0,
        },
        Confidence = plan.Confidence,
        PatchPoints = points,
        Artifacts = (plan.Artifacts ?? new List<GeneratedArtifact>())
            .Where(a => a is not null)
            .Select(a => new GeneratedArtifact
            {
                Name = a.Name,
                Kind = a.Kind,
                RelativePath = a.RelativePath,
                Description = a.Description,
            })
            .ToList(),
        Risks = (plan.Risks ?? new List<RiskItem>())
            .Where(r => r is not null)
            .Select(r => new RiskItem
            {
                Id = r.Id,
                Severity = r.Severity,
                Description = r.Description,
                Mitigation = r.Mitigation,
            })
            .ToList(),
        ManualTodo = (plan.ManualTodo ?? new List<ManualTodoItem>())
            .Where(t => t is not null)
            .Select(t => new ManualTodoItem
            {
                Id = t.Id,
                Title = t.Title,
                Detail = t.Detail,
                Blocking = t.Blocking,
            })
            .ToList(),
    };

    private static ForgeResult<TuningApplication> Invalid(
        string sourcePath,
        string field,
        string problem,
        string? example = null)
    {
        var message = $"tuning.json 校验失败（{sourcePath}）：字段 \"{field}\" {problem}。";
        if (!string.IsNullOrWhiteSpace(example))
        {
            message += $"修正示例：{example}";
        }

        var suggestion = string.IsNullOrWhiteSpace(example)
            ? $"修正 {sourcePath} 后重试；不需要微调时删除该文件即可使用默认方案。"
            : $"按示例修正 {sourcePath} 后重试；不需要微调时删除该文件即可使用默认方案。";
        return ForgeResult<TuningApplication>.Failure(ForgeError.Create(
            ForgeErrorCodes.ProfileInvalid,
            message,
            suggestion));
    }
}
