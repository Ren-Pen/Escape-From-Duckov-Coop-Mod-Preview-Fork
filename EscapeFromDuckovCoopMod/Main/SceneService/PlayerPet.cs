namespace EscapeFromDuckovCoopMod;

// The host's follower is synchronized as AI. Both player and AI replicas
// can carry RemoteReplicaTag, so that tag alone cannot identify a pet.
internal static class PlayerPet
{
    internal static bool IsLocal(CharacterMainControl actor)
    {
        var level = LevelManager.Instance;
        return actor && level && actor == level.PetCharacter;
    }

    internal static bool IsReplica(CharacterMainControl actor)
    {
        if (!actor || !actor.characterPreset) return false;
        var level = LevelManager.Instance;
        var pet = level ? level.PetCharacter : null;
        return pet && actor != pet && actor.characterPreset == pet.characterPreset &&
            actor.Team == pet.Team && actor.TryGetComponent<RemoteAIReplicaTag>(out _);
    }
}
