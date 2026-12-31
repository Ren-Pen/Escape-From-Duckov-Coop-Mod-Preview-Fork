// Escape-From-Duckov-Coop-Mod-Preview
// Copyright (C) 2025  Mr.sans and InitLoader's team
//
// This program is not a free software.
// It's distributed under a license based on AGPL-3.0,
// with strict additional restrictions:
//  YOU MUST NOT use this software for commercial purposes.
//  YOU MUST NOT use this software to run a headless game server.
//  YOU MUST include a conspicuous notice of attribution to
//  Mr-sans-and-InitLoader-s-team/Escape-From-Duckov-Coop-Mod-Preview as the original author.
//
// This program is distributed in the hope that it will be useful,
// but WITHOUT ANY WARRANTY; without even the implied warranty of
// MERCHANTABILITY or FITNESS FOR A PARTICULAR PURPOSE.  See the
// GNU Affero General Public License for more details.

using HarmonyLib;
using UnityEngine.InputSystem;

namespace EscapeFromDuckovCoopMod;

[HarmonyPatch(typeof(CharacterInputControl), "Update")]
internal static class Patch_CharacterInputControl_Update_ChatBlock
{
    private static PlayerInput _disabledByChat;

    internal static void Capture()
    {
        if (!CharacterInputControl.Instance || !GameManager.Instance) return;
        var playerInput = GameManager.MainPlayerInput;
        if (!playerInput || !playerInput.enabled) return;
        _disabledByChat = playerInput;
        playerInput.enabled = false;
        // Suppress cached held fire and movement, including the release
        // callbacks caused by disabling the gameplay action map.
        PauseGameplayInput.Open();
        var manager = CharacterInputControl.Instance.inputManager;
        if (manager)
        {
            manager.SetMoveInput(Vector2.zero);
            manager.SetRunInput(false);
        }
    }

    internal static void Release()
    {
        var previous = _disabledByChat;
        _disabledByChat = null;
        if (previous && !previous.enabled && GameManager.Instance && GameManager.MainPlayerInput == previous)
            previous.enabled = true;
    }

    private static bool Prefix()
    {
        if (MModUI.Instance && MModUI.Instance.IsChatTyping())
        {
            Capture();
            return false;
        }
        if (_disabledByChat) Release();
        return true;
    }
}
