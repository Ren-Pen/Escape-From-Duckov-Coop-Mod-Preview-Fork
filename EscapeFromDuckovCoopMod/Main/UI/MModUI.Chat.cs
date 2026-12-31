using UnityEngine.EventSystems;
using UnityEngine.InputSystem;
using UnityEngine.UI;

namespace EscapeFromDuckovCoopMod;

public partial class MModUI
{
    private CanvasGroup _chatGroup;
    private bool _chatEditing;
    private int _chatOpenedFrame;
    private int _chatCompositionFrame = -2;
    private static readonly System.Reflection.FieldInfo RebindOperation =
        AccessTools.Field(typeof(InputRebinder), "operation");

    // TMP's isFocused is false during activation and can become false before
    // the submit frame ends. Hold the gameplay input lock across both edges.
    internal bool IsChatTyping() => _chatEditing;

    private bool ChatKeyDown() => Input.GetKeyDown(chatToggleKey) ||
        (chatToggleKey == KeyCode.Return && Input.GetKeyDown(KeyCode.KeypadEnter));

    private bool ChatAvailable() => networkStarted && (IsServer || RoomPanel.Joined) &&
        Application.isFocused && !SceneLoader.IsSceneLoading && EventSystem.current &&
        !_roomExit && !_backups && !_shortcutGuide && !(_modeSelection && _modeSelection.IsOpen) &&
        !(_aiSettingsUI && _aiSettingsUI.IsSettingsVisible) && !(PauseMenu.Instance && PauseMenu.Instance.Shown) &&
        !Dialogues.DialogueUI.Active;

    private void UpdateChatInput()
    {
        if (_chatEditing)
        {
            if (!string.IsNullOrEmpty(Input.compositionString)) _chatCompositionFrame = Time.frameCount;
            return;
        }

        if (_chatVisible)
        {
            var settings = CoopAISettings.ActiveGeneral;
            if (!networkStarted || !settings.ShowChatPreview ||
                Time.unscaledTime - _chatPreviewStarted >= settings.ChatPreviewSeconds)
                SetChatVisible(false);
        }

        if (!ChatKeyDown() || !ChatAvailable() || !_chatGroup || !string.IsNullOrEmpty(Input.compositionString)) return;
        // Return must remain available to UI controls, including lobby search,
        // passwords and game input fields, even if TMP just deactivated one.
        var selected = EventSystem.current.currentSelectedGameObject;
        if (selected && selected.activeInHierarchy && selected.GetComponentInParent<Selectable>()) return;
        if (RebindOperation?.GetValue(null) is InputActionRebindingExtensions.RebindingOperation
            { started: true, completed: false, canceled: false }) return;

        _chatEditing = true;
        _chatCompositionFrame = -2;
        SetChatVisible(true);
        FocusChatInput();
        // TMP defers activation until LateUpdate. At low frame rates a quick
        // first letter may already be queued behind the opening Return.
        var keys = Input.inputString;
        var enter = keys.IndexOf('\r');
        if (enter < 0) enter = keys.IndexOf('\n');
        if (enter >= 0 && enter + 1 < keys.Length)
        {
            var tail = keys.Substring(enter + 1).TrimStart('\n');
            if (!tail.Any(char.IsControl)) _components.ChatInput.SetTextWithoutNotify(tail);
        }
        Patch_CharacterInputControl_Update_ChatBlock.Capture();
    }

    private void FocusChatInput()
    {
        _chatOpenedFrame = Time.frameCount;
        SetChatInteraction(true);
        var input = _components.ChatInput;
        EventSystem.current?.SetSelectedGameObject(input.gameObject);
        input.ActivateInputField();
    }

    // One submit path, after EventSystem has processed this frame's text.
    // A candidate confirmation can clear compositionString on the very frame
    // Enter arrives. Let the IME consume that key and keep the draft focused.
    private void LateUpdate()
    {
        if (!_chatEditing) return;
        var input = _components?.ChatInput;
        if (!ChatAvailable() || !input || !input.isActiveAndEnabled ||
            EventSystem.current.currentSelectedGameObject != input.gameObject)
        {
            EndChat(false);
            return;
        }
        if (Time.frameCount == _chatOpenedFrame) return;

        if (!string.IsNullOrEmpty(Input.compositionString)) _chatCompositionFrame = Time.frameCount;
        if (_chatCompositionFrame < Time.frameCount - 1)
        {
            if (Input.GetKeyDown(KeyCode.Escape)) { EndChat(false); return; }
            if (ChatKeyDown()) { EndChat(true); return; }
        }
        if (!input.isFocused) input.ActivateInputField();
    }

    private void EndChat(bool submit)
    {
        _chatEditing = false;
        Patch_CharacterInputControl_Update_ChatBlock.Release();
        var input = _components?.ChatInput;
        var content = submit && input ? input.text?.Trim() : null;
        if (input)
        {
            if (EventSystem.current && EventSystem.current.currentSelectedGameObject == input.gameObject)
                EventSystem.current.SetSelectedGameObject(null);
            input.DeactivateInputField();
            input.SetTextWithoutNotify(string.Empty);
        }
        SetChatInteraction(false);
        if (string.IsNullOrEmpty(content)) SetChatVisible(false);
        else SubmitChatMessage(content);
    }

    private void OnDisable()
    {
        if (_chatEditing) EndChat(false);
    }

    private void SetChatInteraction(bool editing)
    {
        // Keep the input row in the layout even when the field is hidden.
        // The bottom of the message viewport must not follow keyboard focus.
        if (_components?.ChatInput) _components.ChatInput.gameObject.SetActive(editing);
        SetChatHistoryMode(editing);
        if (_chatGroup) _chatGroup.interactable = _chatGroup.blocksRaycasts = editing;
    }

    private void SetChatVisible(bool visible)
    {
        if (_chatVisible == visible || !_chatGroup) return;
        _chatVisible = visible;
        if (isActiveAndEnabled) StartCoroutine(AnimatePanel(_components.ChatPanel, visible));
        else _components.ChatPanel.SetActive(false);
        SetChatInteraction(_chatEditing);
    }

    private void ShowChatTemporarily()
    {
        // Hiding passive previews must never dismiss an active draft or
        // prevent received messages from being added to the history.
        if (_chatEditing) return;
        _chatPreviewStarted = Time.unscaledTime;
        SetChatVisible(CoopAISettings.ActiveGeneral.ShowChatPreview);
    }
}
