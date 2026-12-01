using System.Collections;
using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Il2CppInterop.Runtime.Attributes;
using Il2CppInterop.Runtime.InteropTypes;
using TMPro;
using UnityEngine;
using UnityEngine.SceneManagement;
using UObject = UnityEngine.Object;

namespace AmongLLM.GamePlugin;

public sealed partial class BridgeBehaviour
{
    private const int MaxSequenceDurationMs = 180_000;
    private string? lastScreenId;

    [HideFromIl2Cpp]
    private object GetScreen(string? filter = null)
    {
        filter = string.IsNullOrWhiteSpace(filter) ? null : filter.Trim();
        string scene = SceneManager.GetActiveScene().name;
        Camera? camera = Camera.main;
        var buttons = GetActiveButtons().Select(button =>
        {
            Vector3 pixel = camera ? camera!.WorldToScreenPoint(button.transform.position) : Vector3.zero;
            return new
            {
                instanceId = button.GetInstanceID(),
                buttonId = button.GetInstanceID().ToString(CultureInfo.InvariantCulture),
                name = button.name,
                path = GetHierarchy(button.transform),
                labels = button.GetComponentsInChildren<TMP_Text>().Select(text => text.text).Where(text => !string.IsNullOrWhiteSpace(text)).ToArray(),
                x = pixel.x,
                y = Screen.height - pixel.y,
                onUp = button.OnUp,
                onDown = button.OnDown,
                hold = button.HoldToUse,
                repeat = button.OnRepeat,
                clickable = !button.HoldToUse && !button.OnRepeat && (button.OnUp || button.OnDown)
            };
        }).ToArray();
        var textNodes = UObject.FindObjectsOfType<TMP_Text>()
            .Where(text => text && text.gameObject.activeInHierarchy && !text.GetComponentInParent<TMP_InputField>())
            .Select(text => new { name = text.name, path = GetHierarchy(text.transform), text = text.text })
            .Where(item => !string.IsNullOrWhiteSpace(item.text) &&
                (filter is null || ContainsScreenFilter(item.name, filter) || ContainsScreenFilter(item.path, filter) ||
                 ContainsScreenFilter(item.text, filter))).Take(300).ToArray();
        var inputs = UObject.FindObjectsOfType<TextBoxTMP>().Where(input => input && input.enabled && input.gameObject.activeInHierarchy)
            .Select(input => new { instanceId = input.GetInstanceID(), name = input.name, path = GetHierarchy(input.transform), kind = "TextBoxTMP", sensitive = input.Hidden, text = input.Hidden ? null : input.text })
            .Concat(UObject.FindObjectsOfType<TMP_InputField>().Where(input => input && input.enabled && input.gameObject.activeInHierarchy)
                .Select(input => new { instanceId = input.GetInstanceID(), name = input.name, path = GetHierarchy(input.transform), kind = "TMP_InputField", sensitive = input.inputType == TMP_InputField.InputType.Password, text = input.inputType == TMP_InputField.InputType.Password ? null : input.text })).ToArray();

        var filteredButtons = filter is null ? buttons : buttons.Where(button =>
            ContainsScreenFilter(button.name, filter) || ContainsScreenFilter(button.path, filter) ||
            button.labels.Any(label => ContainsScreenFilter(label, filter))).ToArray();
        var filteredInputs = filter is null ? inputs : inputs.Where(input =>
            ContainsScreenFilter(input.name, filter) || ContainsScreenFilter(input.path, filter) ||
            ContainsScreenFilter(input.kind, filter) || ContainsScreenFilter(input.text, filter)).ToArray();
        string signature = scene + "|" + string.Join("|", buttons.Select(button => button.instanceId.ToString(CultureInfo.InvariantCulture) + ":" + button.clickable + ":" + string.Join("/", button.labels))) + "|" + string.Join(",", inputs.Select(input => input.instanceId));
        lastScreenId = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(signature)))[..16];
        return new { screenId = lastScreenId, scene, frame = Time.frameCount, width = Screen.width, height = Screen.height, buttons = filteredButtons, inputs = filteredInputs, text = textNodes };
    }

    private static bool ContainsScreenFilter(string? value, string filter) =>
        value?.Contains(filter, StringComparison.OrdinalIgnoreCase) == true;

    [HideFromIl2Cpp]
    private object SetText(JsonElement payload)
    {
        var screen = JsonSerializer.SerializeToElement(GetScreen());
        if (GetString(payload, "screenId") != screen.GetProperty("screenId").GetString()) throw new InvalidOperationException("The screen changed; refresh it before setting text.");
        int id = GetInt(payload, "instanceId");
        string text = GetString(payload, "text");
        if (text.Length > MaxStringLength) throw new InvalidOperationException("Text input exceeds 8192 characters.");
        var box = UObject.FindObjectsOfType<TextBoxTMP>().FirstOrDefault(input => input && input.enabled && input.gameObject.activeInHierarchy && input.GetInstanceID() == id);
        if (box)
        {
            box!.SetText(text);
            return new { instanceId = id, length = box.text.Length, sensitive = box.Hidden };
        }
        var tmp = UObject.FindObjectsOfType<TMP_InputField>().FirstOrDefault(input => input && input.enabled && input.gameObject.activeInHierarchy && input.GetInstanceID() == id);
        if (!tmp) throw new InvalidOperationException("The active input control no longer exists.");
        tmp!.text = text;
        return new { instanceId = id, length = tmp.text.Length, sensitive = tmp.inputType == TMP_InputField.InputType.Password };
    }

    [HideFromIl2Cpp]
    private object ClickButton(JsonElement payload)
    {
        JsonElement selector = GetProperty(payload, "selector") ?? payload;
        var suppliedScreen = GetStringOrNull(selector, "screenId") ?? GetStringOrNull(payload, "screenId");
        if (!string.IsNullOrWhiteSpace(suppliedScreen))
        {
            JsonElement snapshot = JsonSerializer.SerializeToElement(GetScreen());
            string actual = snapshot.GetProperty("screenId").GetString()!;
            if (!string.Equals(suppliedScreen, actual, StringComparison.Ordinal)) throw new InvalidOperationException("The screen changed; request a fresh button inventory.");
        }
        PassiveButton target = ResolveButton(selector);
        InvokeButton(target);
        return new { clicked = target.GetInstanceID(), name = target.name, frame = Time.frameCount, screenId = lastScreenId };
    }

    [HideFromIl2Cpp]
    private IEnumerator RunClickSequence(CommandWork work, Action<object?> setResult)
    {
        JsonElement steps = GetProperty(work.Payload, "steps") ?? throw new InvalidOperationException("steps is required.");
        if (steps.ValueKind != JsonValueKind.Array || steps.GetArrayLength() == 0 || steps.GetArrayLength() > 64)
            throw new InvalidOperationException("steps must contain 1 to 64 actions.");
        int maxDurationMs = GetIntOr(work.Payload, "timeoutMs", MaxSequenceDurationMs);
        if (maxDurationMs is < 1 or > MaxSequenceDurationMs) throw new InvalidOperationException("timeoutMs must be between 1 and 180000.");
        float deadline = Time.realtimeSinceStartup + maxDurationMs / 1000f;
        int completed = 0;
        foreach (JsonElement step in steps.EnumerateArray())
        {
            if (Time.realtimeSinceStartup >= deadline) throw new TimeoutException("Click sequence exceeded its overall timeout.");
            string kind = GetStringOr(step, "kind", GetStringOr(step, "type", ""));
            if (kind == "wait")
            {
                int milliseconds = GetInt(step, "milliseconds");
                if (milliseconds < 0 || milliseconds > 60_000) throw new InvalidOperationException("wait milliseconds must be between 0 and 60000.");
                float waitUntil = Math.Min(deadline, Time.realtimeSinceStartup + milliseconds / 1000f);
                while (Time.realtimeSinceStartup < waitUntil) yield return null;
                if (Time.realtimeSinceStartup >= deadline) throw new TimeoutException("Click sequence exceeded its overall timeout.");
            }
            else if (kind is "waitForButton" or "click")
            {
                JsonElement selector = GetProperty(step, "selector") ?? throw new InvalidOperationException("Button selector is required.");
                int timeoutMs = GetIntOr(step, "timeoutMs", ButtonWait.DefaultTimeoutMs);
                foreach (var wait in ButtonWait.UntilAvailable(() => TryResolveButton(selector, out _), () => Time.realtimeSinceStartup, deadline, timeoutMs)) yield return wait;
                if (kind == "click") ClickButton(step);
            }
            else
            {
                throw new InvalidOperationException($"Unsupported click_sequence step '{kind}'.");
            }
            completed++;
            work.Session.TrySend(new { type = "progress", id = work.Id, progress = completed, total = steps.GetArrayLength(), message = $"Completed step {completed}." });
            yield return null;
        }
        setResult(new { completedSteps = completed, totalSteps = steps.GetArrayLength(), frame = Time.frameCount });
    }

    private static PassiveButton ResolveButton(JsonElement selector)
    {
        if (!TryResolveButton(selector, out PassiveButton? button)) throw new InvalidOperationException("No active button matches the selector.");
        return button!;
    }

    private static bool TryResolveButton(JsonElement selector, out PassiveButton? button)
    {
        if (selector.ValueKind != JsonValueKind.Object) throw new InvalidOperationException("A button selector must be an object.");
        int? instanceId = selector.TryGetProperty("instanceId", out JsonElement id) && id.TryGetInt32(out int parsedId) ? parsedId : null;
        if (selector.TryGetProperty("buttonId", out var buttonId) && int.TryParse(buttonId.ToString(), out var numericId)) instanceId = numericId;
        string? name = GetStringOrNull(selector, "name");
        string? path = GetStringOrNull(selector, "path");
        string? label = GetStringOrNull(selector, "labelContains");
        string? exactLabel = GetStringOrNull(selector, "label");
        string? scene = GetStringOrNull(selector, "scene");
        if (!string.IsNullOrEmpty(scene) && scene != SceneManager.GetActiveScene().name) { button = null; return false; }
        PassiveButton[] matches = GetActiveButtons().Where(candidate => !candidate.HoldToUse && !candidate.OnRepeat && (candidate.OnUp || candidate.OnDown)).Where(candidate =>
        {
            if (instanceId.HasValue && candidate.GetInstanceID() != instanceId.Value) return false;
            if (name != null && !string.Equals(candidate.name, name, StringComparison.Ordinal)) return false;
            if (path != null && !string.Equals(GetHierarchy(candidate.transform), path, StringComparison.Ordinal)) return false;
            if (label != null && !candidate.GetComponentsInChildren<TMP_Text>().Any(text => text.text.Contains(label, StringComparison.OrdinalIgnoreCase))) return false;
            if (exactLabel != null && !candidate.GetComponentsInChildren<TMP_Text>().Any(text => string.Equals(text.text, exactLabel, StringComparison.OrdinalIgnoreCase))) return false;
            return instanceId.HasValue || name != null || path != null || label != null || exactLabel != null;
        }).Take(2).ToArray();
        if (matches.Length != 1) { button = null; return false; }
        button = matches[0];
        return true;
    }

    private static void InvokeButton(PassiveButton button)
    {
        if (!button || !button.enabled || !button.gameObject.activeInHierarchy) throw new InvalidOperationException("Button is no longer active.");
        if (button.HoldToUse || button.OnRepeat) throw new InvalidOperationException("Hold/repeat buttons require timed input and are not supported by click operations.");
        if (button.OnUp) button.ReceiveClickUp();
        else if (button.OnDown) button.ReceiveClickDown();
        else throw new InvalidOperationException("Button does not expose a click-up or click-down event.");
    }

    private static IEnumerable<PassiveButton> GetActiveButtons() => UObject.FindObjectsOfType<PassiveButton>().Where(button => button && button.enabled && button.gameObject.activeInHierarchy);

    private static string GetHierarchy(Transform transform)
    {
        var parts = new List<string>();
        for (Transform? current = transform; current && parts.Count < 30; current = current!.parent) parts.Add(current!.name);
        parts.Reverse();
        return string.Join("/", parts);
    }
}
