using Duckov.Buildings;
using Duckov.Economy;
using Duckov.Scenes;
using Duckov.Utilities;
using ItemStatsSystem;

namespace EscapeFromDuckovCoopMod;

internal static class PingTargeting
{
    private static readonly System.Reflection.FieldInfo DefaultKey =
        AccessTools.Field(typeof(InteractableBase), "defaultInteractNameKey");
    private static readonly System.Reflection.FieldInfo BoxKey =
        AccessTools.Field(typeof(InteractableLootbox), "displayNameKey");

    // Only run on a click. The camera ray can pass through several overlapping
    // interaction volumes before reaching the surface under the reticle.
    internal static bool TryPick(Vector2 screen, out Vector3 position, out PingKind kind, out int itemTypeId,
        out string landmarkKey, out byte itemLevel)
    {
        position = default;
        kind = PingKind.Move;
        itemTypeId = 0;
        landmarkKey = null;
        itemLevel = 0;
        var main = CharacterMainControl.Main;
        var camera = GameCamera.Instance ? GameCamera.Instance.renderCamera : null;
        if (!main || !camera || !camera.pixelRect.Contains(screen)) return false;

        var ray = camera.ScreenPointToRay(screen);
        var layers = GameplayDataSettings.Layers;
        var terrain = layers.groundLayerMask.value | layers.wallLayerMask.value;
        var blockers = terrain | layers.fowBlockLayers.value;
        var eye = main.transform.position + Vector3.up;
        bool hasSurface = Physics.Raycast(ray, out var surface, camera.farClipPlane, terrain, QueryTriggerInteraction.Ignore);
        float limit = hasSurface ? surface.distance + .05f : camera.farClipPlane;
        var choice = (surface.point, PingKind.Move, (Item)null, (string)null);
        var atBase = LevelManager.Instance && LevelManager.Instance.IsBaseLevel;
        float best = float.PositiveInfinity;
        foreach (var hit in Physics.RaycastAll(ray, limit, Physics.AllLayers, QueryTriggerInteraction.Collide))
        {
            var collider = hit.collider;
            if (!collider) continue;
            var receiver = collider.GetComponent<DamageReceiver>();
            var actor = receiver && receiver.health ? receiver.health.TryGetCharacter() : null;
            if (!actor) actor = collider.GetComponentInParent<CharacterMainControl>();
            if (actor == main) continue;
            if (actor && TryCharacter(actor, out var characterKind))
            {
                var point = actor.transform.position;
                var center = point + Vector3.up * (characterKind == PingKind.Rescue ? .3f : .65f);
                // A hit on a damage receiver is more precise than the large
                // proximity triggers used by the rescue and loot prompts.
                float score;
                if (receiver) score = hit.distance - limit;
                else if (!TryFocus(center, .62f, out score)) continue;
                if (score >= best || Physics.Linecast(eye, center, blockers, QueryTriggerInteraction.Ignore)) continue;
                // Only a snapshot leaves this method. Never follow the target.
                Set(point, characterKind, score);
                continue;
            }
            // Neutral NPCs can offer services. Never reinterpret equipment
            // worn by another character as a loose item.
            if (actor)
            {
                if (!actor.Hidden) Landmark(collider, true);
                continue;
            }

            var pickup = collider.GetComponentInParent<InteractablePickup>();
            var agent = pickup ? pickup.ItemAgent : collider.GetComponentInParent<DuckovItemAgent>();
            if (agent && agent.AgentType == ItemAgent.AgentTypes.pickUp && agent.Item && agent.Item.TypeID > 0)
            {
                var point = pickup ? pickup.transform.TransformPoint(pickup.interactMarkerOffset) : agent.transform.position;
                if (TryFocus(point, .44f, out float score) && score < best && Visible(point, agent.transform))
                    Set(point, PingKind.Item, score, agent.Item);
                continue;
            }

            var exit = collider.GetComponentInParent<CountDownArea>();
            if (exit && exit.isActiveAndEnabled && float.IsPositiveInfinity(best) &&
                hasSurface && collider.bounds.Contains(surface.point + Vector3.up * .1f))
            {
                Set(exit.transform.position, PingKind.Exit, float.MaxValue);
                continue;
            }
            // ExplosiveOilBarrel.BuildIndex uses the same prefab name. Its
            // damage collider can be a child of the object in the registry.
            var barrel = Barrel(collider.transform);
            if (barrel)
            {
                var center = collider.bounds.center;
                if (TryFocus(center, .85f, out float score, barrel) && score < best && Visible(center, barrel))
                    Set(center, PingKind.Barrel, score);
                continue;
            }
            Landmark(collider, true);
        }

        // The rendered model can block the ray before it reaches a sibling
        // interaction trigger. Query the same layer as CA_Interact on click.
        if (hasSurface && choice.Item2 is (PingKind.Move or PingKind.Exit or PingKind.Facility or PingKind.Passage))
            foreach (var nearby in Physics.OverlapSphere(surface.point, 2.25f, LayerMask.GetMask("Interactable"), QueryTriggerInteraction.Collide))
                if (nearby) Landmark(nearby, false);

        (position, kind, var item, landmarkKey) = choice;
        if (item)
        {
            itemTypeId = item.TypeID;
            itemLevel = PingItemStyle.Level(item);
        }
        return hasSurface || kind != PingKind.Move;

        void Landmark(Collider collider, bool direct)
        {
            // Match the game's collider first. CheckInteractable may stop the
            // current interaction, so only read components and marker fields.
            var interaction = collider.GetComponentInParent<InteractableBase>();
            if (interaction is InteractablePickup or RescueInteraction) return;
            var building = atBase ? collider.GetComponentInParent<Building>() : null;
            if (!interaction && (!building || !direct)) return;
            if (interaction && (!interaction.isActiveAndEnabled ||
                interaction.interactCollider && !interaction.interactCollider.enabled)) return;
            if (!direct)
            {
                var actor = collider.GetComponentInParent<CharacterMainControl>();
                if (actor && (actor == main || actor.Hidden || TryCharacter(actor, out _))) return;
            }
            var isBox = interaction is InteractableLootbox;
            var door = interaction && !isBox ? interaction.GetComponentInParent<global::Door>() : null;
            if (door && door.Interact != interaction) door = null;
            var owner = door ? door.transform : building && !isBox ? building.transform : interaction.transform;
            var point = interaction ? interaction.transform.TransformPoint(interaction.interactMarkerOffset) : collider.bounds.center;
            // A shared ancestor alone is insufficient. The marker must also
            // be close to the body hit by the cursor and to the hit itself.
            bool onModel = interaction && hasSurface && interaction.transform.parent &&
                (surface.collider.transform.IsChildOf(interaction.transform.parent) ||
                 door && surface.collider.transform.IsChildOf(door.transform)) &&
                (point - surface.point).sqrMagnitude <= 2.5f * 2.5f &&
                surface.collider.bounds.SqrDistance(point) <= .5f * .5f;
            if (isBox && !direct && !onModel) return;
            float score;
            if (onModel)
            {
                // Only the exact surface hit by the camera may occlude the
                // prompt here. A different collider still blocks the ping.
                if (!Visible(point, owner, surface.collider)) return;
                score = Mathf.Min(.5f, (point - surface.point).sqrMagnitude * .08f);
            }
            else
            {
                var radius = isBox ? .85f : direct ? 1.6f : .95f;
                if (!TryFocus(point, radius, out score, owner))
                {
                    if (!direct || isBox) return;
                    point = collider.bounds.center;
                    if (!TryFocus(point, radius, out score, owner)) return;
                }
                if (!Visible(point, owner)) return;
            }
            if (!isBox) score += onModel ? .55f : direct ? .6f : 2f;
            if (score >= best) return;
            if (isBox)
            {
                Set(point, PingKind.Container, score, key: KeyOf(interaction) ?? "UI_LootBox_Normal");
                return;
            }
            var key = interaction ? KeyOf(interaction) : null;
            PingKind type;
            if (interaction is MultiSceneTeleporter link)
            {
                type = link.Target.SceneID?.IndexOf("Cellar", StringComparison.OrdinalIgnoreCase) >= 0
                    ? PingKind.Entrance : PingKind.Passage;
                if (type == PingKind.Entrance || key == "UI_Interact_Move") key = null;
            }
            else if (interaction is SimpleTeleporter || key is "UI_Interact_GoDown" or "UI_Interact_GoUp" or "UI_Interact_ExitBunker")
            {
                type = PingKind.Passage;
                if (key == "UI_Interact_Move") key = null;
            }
            else
            {
                // Object names are more useful than actions like "Trade".
                // Identification does not depend on having a translated name.
                var shop = interaction ? interaction.GetComponentInParent<StockShop>() : null;
                if (shop && SquadPingRpc.IsLandmarkKey(shop.DisplayNameKey)) key = shop.DisplayNameKey;
                else if (door) key = SquadPingRpc.DoorKey;
                else if (building && SquadPingRpc.IsLandmarkKey(building.DisplayNameKey)) key = building.DisplayNameKey;
                type = PingKind.Facility;
            }
            Set(point, type, score, key: key);
        }

        bool TryFocus(Vector3 point, float radius, out float score, Transform owner = null)
        {
            // Don't let a large interaction trigger steal clicks from adjacent objects.
            float depth = Vector3.Dot(point - ray.origin, ray.direction);
            score = (point - ray.GetPoint(depth)).sqrMagnitude;
            return depth > 0 && score <= radius * radius &&
                   (depth <= limit + .1f || owner && hasSurface && surface.collider.transform.IsChildOf(owner));
        }

        bool Visible(Vector3 point, Transform owner, Collider body = null) =>
            !Physics.Linecast(eye, point + Vector3.up * .1f, out var obstruction, blockers, QueryTriggerInteraction.Ignore) ||
            obstruction.collider == body || obstruction.collider.transform.IsChildOf(owner);

        void Set(Vector3 point, PingKind selected, float score, Item picked = null, string key = null)
        {
            choice = (point, selected, picked, key);
            best = score;
        }
    }

    private static string KeyOf(InteractableBase target)
    {
        var key = target.overrideInteractName ? target._overrideInteractNameKey : DefaultKey?.GetValue(target) as string;
        if (key == "UI_Interact_OpenStorage") return "UI_Inventory_Storage";
        if (target is InteractableLootbox box)
        {
            if (string.IsNullOrEmpty(key) || key == "UI_LootBox_Open" || !key.StartsWith("UI_LootBox_", StringComparison.Ordinal))
                key = BoxKey?.GetValue(box) as string;
            if (key == "UI_LootBox_Open") return null;
        }
        return SquadPingRpc.IsLandmarkKey(key) ? key : null;
    }

    private static Transform Barrel(Transform part)
    {
        for (var t = part; t; t = t.parent)
            if (t.name.IndexOf("Explosive_OilBarrel", StringComparison.OrdinalIgnoreCase) >= 0) return t;
        return null;
    }

    private static bool TryCharacter(CharacterMainControl actor, out PingKind kind)
    {
        kind = PingKind.Rescue;
        if (NetService.Instance != null && NetService.Instance.TryGetPlayerId(actor, out var id))
            return RescueSession.ReadStatus(id).phase is RescuePhase.Down or RescuePhase.Body;

        kind = PingKind.Enemy;
        return !actor.Hidden && actor.Health && !actor.Health.IsDead && actor.Health.CurrentHealth > 0 &&
               actor.Team is not (Teams.middle or Teams.all) && Team.IsEnemy(Teams.player, actor.Team);
    }
}
