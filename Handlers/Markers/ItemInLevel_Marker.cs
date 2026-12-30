using AIGraph;
using GameData;
using Hikaria.ItemMarker.Framework;
using Hikaria.ItemMarker.Managers;
using Hikaria.ItemMarker.SessionMarks;
using Il2CppInterop.Runtime.Attributes;
using LevelGeneration;
using Player;
using SNetwork;
using UnityEngine;

namespace Hikaria.ItemMarker.Handlers.Markers
{
    public class ItemInLevel_Marker : ItemMarkerBase
    {
        public ItemInLevel_Marker(IntPtr ptr) : base(ptr) { }

        [HideFromIl2Cpp]
        public override void SetupNavMarker(Component comp)
        {
            m_item = comp.Cast<ItemInLevel>();
            var itemDataBlock = m_item.ItemDataBlock;
            if (!ValidItemSlots.Contains(itemDataBlock.inventorySlot))
            {
                // This instance refuses a marker of this type for good; the session scan remembers that for the rest of the
                // level instead of adding and destroying one component per command.
                SessionMarkRefuseHost();
                Destroy(this);
                return;
            }

            // The very same delegate object is kept, so the subscription below can be taken back in OnDestroy. A delegate
            // built inside add_… could never be removed again, and every command-created marker on this item would leave one
            // more subscriber behind on the item's own sync (see OnDestroy and SessionMarkScanner.Host).
            m_syncStateHandler = OnItemStateChange;
            m_item.internalSync.add_OnSyncStateChange(m_syncStateHandler);
            m_navMarkerPlacer = m_item.GetComponent<PlaceNavMarkerOnGO>();
            m_itemSlot = itemDataBlock.inventorySlot;
            m_itemShowUses = !itemDataBlock.GUIShowAmmoInfinite && itemDataBlock.GUIShowAmmoTotalRel;
            m_markerShowPin = true;
            switch (PlayerAmmoStorage.GetAmmoTypeFromSlot(itemDataBlock.inventorySlot))
            {
                case AmmoType.CurrentConsumable:
                    m_itemCostOfBullet = 1f;
                    if (itemDataBlock.ConsumableAmmoMax == m_itemCostOfBullet)
                        m_itemShowUses = false;
                    break;
                case AmmoType.ResourcePackRel:
                    m_itemCostOfBullet = 20f;
                    break;
                default:
                    m_itemShowUses = false;
                    break;
            }
            m_marker = GuiManager.NavMarkerLayer.PrepareGenericMarker(m_item.gameObject);
            m_markerStyle = GetComponentInChildren<iPlayerPingTarget>()?.PingTargetStyle ?? eNavMarkerStyle.LocationBeacon;
            m_markerTitle = itemDataBlock.publicName;
            m_terminalItem = m_item.GetComponentInChildren<LG_GenericTerminalItem>();
            string configuredIconFileName = null;
            if (ItemInLevelMarkerDefinitions.Value.TryGetValue(itemDataBlock.persistentID, out var desc))
            {
                if (desc.IgnoreThisItem)
                {
                    // The player excluded this item: it refuses a marker for good, and the scan stops asking for the rest of
                    // the level.
                    SessionMarkRefuseHost();
                    Destroy(this);
                    return;
                }
                m_markerColor = desc.Color.ToUnityColor();
                m_markerTitle = desc.CustomTitle;
                switch (desc.TitleType)
                {
                    case ItemMarkerTitleProviderType.PublicName:
                        m_markerTitle = m_item.PublicName;
                        break;
                    case ItemMarkerTitleProviderType.TerminalItemKey:
                        m_markerTitleUseTerminalItemKey = true;
                        if (m_terminalItem != null)
                            m_markerTitle = m_terminalItem.TerminalItemKey;
                        break;
                    case ItemMarkerTitleProviderType.Custom:
                        m_markerTitle = desc.CustomTitle;
                        break;
                }
                m_markerVisibleUpdateMode = desc.VisibleUpdateMode;
                m_markerVisibleWorldDistance = desc.VisibleWorldDistance;
                m_markerVisibleCourseNodeDistance = desc.VisibleCourseNodeDistance;
                m_markerAlpha = desc.Alpha;
                m_markerAlphaADS = desc.AlphaADS;
                m_markerAlwaysShowTitle = desc.AlwaysShowTitle;
                m_markerAlwaysShowDistance = desc.AlwaysShowDistance;
                m_markerPlayerPingFadeOutTime = desc.PlayerPingFadeOutTime;
                m_markerTerminalPingFadeOutTime = desc.TerminalPingFadeOutTime;
                if (desc.UseCustomIcon)
                    configuredIconFileName = desc.CustomIconFileName;
            }

            ItemInLevelMarkerLookup[m_item.GetInstanceID()] = this;

            base.SetupNavMarker(comp);

            // A marker hosted by the session scan long after the item's own setup hook has never seen a state change, so it
            // has to read the state the item is in right now. Without this the lazy marker stays "not placed", and a command
            // that has to answer for that instance would silently skip it (SessionMarkEligible).
            try
            {
                m_isPlacedInLevel = m_item.internalSync.GetCurrentState().status == ePickupItemStatus.PlacedInLevel;
                UpdateItemUsesLeft();
            }
            catch (Exception)
            {
                // An unreadable sync state keeps the marker out of a scan's eligibility; nothing else changes.
            }

            // The game's own sprite is remembered before a configured icon replaces it: it is the fallback of every
            // later icon-group switch and it is never destroyed by the icon manager.
            CaptureNativeIconSprites();
            if (!string.IsNullOrEmpty(configuredIconFileName))
            {
                IconManager.TryGetCustomIcon(configuredIconFileName, out var sprite);
                ApplyIconSprite(sprite);
            }

            if (m_itemSlot == InventorySlot.InLevelCarry)
                UpdateMarkerTitle();

            GameEventAPI.OnGameStateChanged += OnGameStateChanged;
        }

        /// <summary>
        /// Re-applies the configured sprite to every placed item marker; used after a live icon-group switch so the
        /// markers that already exist pick up the new group without restarting the game. A marker whose item has no
        /// sprite in the new group (or no configured icon at all) goes back to the sprite the game itself assigned, so
        /// no renderer keeps a sprite that <see cref="IconManager"/> destroyed during the switch.
        /// </summary>
        [HideFromIl2Cpp]
        internal static void RefreshAllIcons()
        {
            var markers = new List<ItemInLevel_Marker>(ItemInLevelMarkerLookup.Values);
            foreach (var marker in markers)
            {
                if (marker == null || marker.m_item == null || marker.m_marker == null)
                    continue;

                try
                {
                    var itemDataBlock = marker.m_item.ItemDataBlock;
                    if (itemDataBlock == null)
                        continue;

                    Sprite sprite = null;
                    if (ItemInLevelMarkerDefinitions.Value.TryGetValue(itemDataBlock.persistentID, out var desc) && desc.UseCustomIcon)
                        IconManager.TryGetCustomIcon(desc.CustomIconFileName, out sprite);

                    // sprite is null when the loaded group has no icon for this item; ApplyIconSprite then restores the
                    // native game icon instead of leaving the sprite of the previous group behind.
                    marker.ApplyIconSprite(sprite);
                }
                catch (Exception ex)
                {
                    Logs.LogWarning($"Failed to refresh the marker icon of item instance {marker.m_item.GetInstanceID()}: {ex.Message}");
                }
            }
        }

        /// <summary>
        /// Puts every placed marker back on a game owned icon. Called by <see cref="IconManager"/> right before the
        /// sprites of the previous icon group are destroyed, so no renderer holds a destroyed sprite - not even when
        /// the following reload and rebind aborts. A marker that cannot prove that every one of its icon renderers was
        /// detached is recorded in <see cref="UnreleasedIconMarkerInstanceIds"/>; the icon manager then keeps the old
        /// assets alive instead of destroying a sprite that is still referenced somewhere.
        /// </summary>
        [HideFromIl2Cpp]
        internal static void ReleaseCustomIcons()
        {
            UnreleasedIconMarkerInstanceIds.Clear();
            var markers = new List<ItemInLevel_Marker>(ItemInLevelMarkerLookup.Values);
            foreach (var marker in markers)
            {
                if (marker == null || marker.m_marker == null)
                    continue;

                try
                {
                    if (!marker.ApplyIconSprite(null))
                        UnreleasedIconMarkerInstanceIds.Add(marker.IconOwnerInstanceId);
                }
                catch (Exception ex)
                {
                    UnreleasedIconMarkerInstanceIds.Add(marker.IconOwnerInstanceId);
                    Logs.LogWarning($"Failed to restore the native icon of a placed item marker: {ex.Message}");
                }
            }
        }

        /// <summary>
        /// Remembers the sprite the game itself put on the icon renderers of this marker before the mod overrides it.
        /// Those sprites belong to the game, survive a group switch and are therefore the safe fallback.
        /// </summary>
        [HideFromIl2Cpp]
        private void CaptureNativeIconSprites()
        {
            if (m_marker == null || m_marker.m_iconHolder == null)
                return;

            var renderers = m_marker.m_iconHolder.GetComponentsInChildren<SpriteRenderer>(true);
            foreach (var renderer in renderers)
            {
                if (renderer == null || IndexOfIconRenderer(renderer) >= 0)
                    continue;

                var native = renderer.sprite;
                if (native == null)
                    continue;

                m_iconRenderers.Add(renderer);
                m_nativeIconSprites.Add(native);
            }
        }

        /// <summary>
        /// Binds one sprite to every icon renderer of this marker. A null sprite - the item has no configured icon or
        /// the loaded group does not provide it - restores a game owned icon; a renderer whose native sprite was never
        /// captured is assigned null, the legal "no sprite" state of a Unity renderer, instead of being skipped,
        /// because a skipped renderer would keep the group sprite that the icon manager is about to destroy.
        /// Returns false when a renderer still shows the retired group sprite afterwards, i.e. when the detach of this
        /// marker could not be proven.
        /// </summary>
        [HideFromIl2Cpp]
        private bool ApplyIconSprite(Sprite sprite)
        {
            if (m_marker == null || m_marker.m_iconHolder == null)
                return true;

            Sprite retired = m_appliedIconSprite;
            var renderers = m_marker.m_iconHolder.GetComponentsInChildren<SpriteRenderer>(true);
            IconBottomAnchorResult anchor = default;
            bool hasCustomSprite = IconManager.IsCustomIconSprite(sprite);
            bool hasAnchor = hasCustomSprite && IconManager.TryGetBottomAnchor(sprite, out anchor);
            foreach (var renderer in renderers)
            {
                if (renderer == null)
                    continue;

                // The assignment is never skipped: without a captured snapshot NativeIconSpriteFor yields null, which
                // clears the renderer instead of leaving the soon to be destroyed group sprite behind.
                renderer.sprite = sprite != null ? sprite : NativeIconSpriteFor(renderer);
                ApplyIconAnchor(renderer, hasCustomSprite, hasAnchor, anchor);
            }

            m_appliedIconSprite = sprite;
            return sprite != null || !StillShowsSprite(retired);
        }

        /// <summary>
        /// Applies the visible-bottom anchor of one custom icon to the icon node of one renderer. 1.2.0 fits the visible body
        /// into the reference box, which moves the lower edge of that body up by an icon-specific amount while the sprite keeps
        /// its centred pivot; the marker puts it back by moving the icon node down by that amount.
        /// <para>
        /// Only a renderer that really draws the sprite by its bounds, whose sprite was measured, and whose offset is not zero
        /// is touched at all (<see cref="IconAnchorPolicy.TryGetAnchorWrite"/>): a Sliced or Tiled renderer is driven by
        /// <c>renderer.size</c> and ignores the sprite's pixels-per-unit, so the same local offset would move the picture by a
        /// fraction of that 120-unit box while the content fit never moved it at all. Those renderers, a game-owned sprite, an
        /// unmeasured icon and an icon that needs no correction are left exactly where they are - no position is read into
        /// state and none is written.
        /// </para>
        /// <para>
        /// The write is absolute: the node's pre-mod <c>localPosition.y</c> is captured once, right before the first offset is
        /// written, and every later write is "that baseline + the current offset", so re-binding an icon, a group switch or a
        /// repeated apply cannot accumulate anything. A node this mod did move is put back on its own baseline - once - as soon
        /// as it stops qualifying (game-owned sprite, unmeasured icon, another draw mode), so a renderer that switches back to
        /// the game's icon cannot keep the offset; a node this mod never moved is never written. x and z are passed through
        /// untouched, so nothing moves horizontally.
        /// </para>
        /// </summary>
        [HideFromIl2Cpp]
        private void ApplyIconAnchor(SpriteRenderer renderer, bool hasCustomSprite, bool hasAnchor, in IconBottomAnchorResult anchor)
        {
            Transform node = renderer.transform;
            int nodeId = node.GetInstanceID();
            int drawMode = (int)renderer.drawMode;

            // Whether to write at all is decided by the pure policy: Simple draw mode, a measured custom sprite and a
            // non-zero offset on a node with a usable scale - nothing else may move the icon.
            bool written = IconAnchorPolicy.TryGetAnchorWrite(
                anchor, hasCustomSprite, hasAnchor, drawMode, node.localScale.y, node.lossyScale.y,
                out IconAnchorKind kind, out float localOffset, out float worldOffset);

            if (written)
            {
                if (!m_iconLocalYBaselines.TryGetValue(nodeId, out float baseline))
                {
                    // Captured immediately before this mod writes the node: the prefab value, which is what keeps the write
                    // absolute. A node that is never corrected never enters this map.
                    baseline = node.localPosition.y;
                    m_iconLocalYBaselines[nodeId] = baseline;
                }

                Vector3 position = node.localPosition;
                node.localPosition = new Vector3(position.x, baseline + localOffset, position.z);
            }
            else if (m_iconLocalYBaselines.TryGetValue(nodeId, out float writtenBaseline))
            {
                // This node still carries an offset of ours and no longer qualifies: undo exactly what this mod wrote once,
                // then forget the node so it is never touched again.
                Vector3 position = node.localPosition;
                node.localPosition = new Vector3(position.x, writtenBaseline, position.z);
                m_iconLocalYBaselines.Remove(nodeId);
            }

            // The style that is actually drawn decides what the placement diagnostic reports; the other style children are
            // handled the same way, so a later style switch does not need another pass.
            if (renderer.gameObject.activeInHierarchy)
            {
                m_iconAnchorKind = kind;
                m_iconAnchorDrawMode = drawMode;
                m_iconAnchorLocalY = written ? localOffset : 0f;
                m_iconAnchorWorldY = written ? worldOffset : 0f;
            }
        }

        [HideFromIl2Cpp]
        private Sprite FirstNativeIconSprite()
        {
            foreach (var native in m_nativeIconSprites)
            {
                if (native != null)
                    return native;
            }

            return null;
        }

        /// <summary>
        /// Game owned sprite for one icon renderer: the snapshot the renderer itself carried before the mod replaced it,
        /// else a snapshot of the same icon holder (also game owned and never destroyed by <see cref="IconManager"/>),
        /// else null. Null is the only value that stays safe without a snapshot: the renderer then shows no sprite at
        /// all instead of an object the icon manager destroys right after this call.
        /// </summary>
        [HideFromIl2Cpp]
        private Sprite NativeIconSpriteFor(SpriteRenderer renderer)
        {
            int index = IndexOfIconRenderer(renderer);
            if (index >= 0)
            {
                Sprite native = m_nativeIconSprites[index];
                if (native != null)
                    return native;
            }

            return FirstNativeIconSprite();
        }

        /// <summary>True while one of the icon renderers of this marker still shows <paramref name="retired"/>.</summary>
        [HideFromIl2Cpp]
        private bool StillShowsSprite(Sprite retired)
        {
            if (retired == null)
                return false;

            // The captured list is checked as well: it still names the renderers a replaced icon holder used to own.
            for (int i = 0; i < m_iconRenderers.Count; i++)
            {
                var captured = m_iconRenderers[i];
                if (captured != null && IsSameSprite(captured.sprite, retired))
                    return true;
            }

            if (m_marker == null || m_marker.m_iconHolder == null)
                return false;

            var renderers = m_marker.m_iconHolder.GetComponentsInChildren<SpriteRenderer>(true);
            foreach (var renderer in renderers)
            {
                if (renderer != null && IsSameSprite(renderer.sprite, retired))
                    return true;
            }

            return false;
        }

        /// <summary>
        /// Compares two Unity objects by their native pointer: Unity's == operator reports a destroyed object as null
        /// and Il2CppInterop hands out a new wrapper per property read (Il2CppObjectBase does not override Equals), so
        /// reference or Equals equality would miss a renderer that still points at the retired sprite.
        /// </summary>
        [HideFromIl2Cpp]
        private static bool IsSameSprite(Sprite left, Sprite right)
        {
            if (left == null || right == null)
                return false;

            return ReferenceEquals(left, right) || left.Pointer == right.Pointer;
        }

        [HideFromIl2Cpp]
        private int IconOwnerInstanceId
        {
            get
            {
                try
                {
                    return m_item != null ? m_item.GetInstanceID() : 0;
                }
                catch (Exception)
                {
                    return 0;
                }
            }
        }

        [HideFromIl2Cpp]
        private int IndexOfIconRenderer(SpriteRenderer renderer)
        {
            for (int i = 0; i < m_iconRenderers.Count; i++)
            {
                if (m_iconRenderers[i] == renderer)
                    return i;
            }

            return -1;
        }


        private bool _restoreNative;

        [HideFromIl2Cpp]
        private void SuppressNativeMarker()
        {
            if (!ItemMarkerProMax.Plugin.MarkersEnabled) return;
            var native = m_navMarkerPlacer?.m_marker;
            if (native == null || !native.IsVisible) return;
            _restoreNative = true;
            native.SetVisible(false);
        }

        [HideFromIl2Cpp]
        internal override void ApplyModuleVisibility(bool active)
        {
            if (active && IsPlacedInLevel) SuppressNativeMarker();
            base.ApplyModuleVisibility(active && IsPlacedInLevel);
            if (!active && _restoreNative && IsPlacedInLevel) m_navMarkerPlacer?.m_marker?.SetVisible(true);
            if (!active) _restoreNative = false;
        }

        protected override void Update()
        {
            if (!ItemMarkerProMax.Plugin.MarkersEnabled) return;
            if (!IsPlacedInLevel)
            {
                AttemptInteract(eNavMarkerInteractionType.Hide);
                return;
            }

            base.Update();
        }

        protected override void OnDestroy()
        {
            m_iconRenderers.Clear();
            m_iconLocalYBaselines.Clear();
            m_nativeIconSprites.Clear();

            // The subscription of SetupNavMarker is taken back symmetrically, with the very delegate object that was
            // subscribed. Without this, every marker this mod destroyed (a command-created marker for an item whose own hook
            // ran later, a re-hosted instance) would stay subscribed on the item's sync for the rest of the level - and a
            // command that has to build markers across the whole level would leave one dead subscriber per attempt.
            UnsubscribeFromItemSync();

            ItemInLevelMarkerLookup.Remove(m_item.GetInstanceID());
            base.OnDestroy();
            GameEventAPI.OnGameStateChanged -= OnGameStateChanged;
        }

        /// <summary>
        /// Removes this marker's state subscription from the item's own sync, once. Called from <see cref="OnDestroy"/> and
        /// safe to call when the subscription was never made (an item whose slot refused the marker) or the sync is already
        /// gone.
        /// </summary>
        [HideFromIl2Cpp]
        private void UnsubscribeFromItemSync()
        {
            Action<ePickupItemStatus, pPickupPlacement, PlayerAgent, bool> handler = m_syncStateHandler;
            if (handler == null)
                return;

            m_syncStateHandler = null;
            try
            {
                if (m_item != null && m_item.internalSync != null)
                    m_item.internalSync.remove_OnSyncStateChange(handler);
            }
            catch (Exception)
            {
                // A sync that is already being torn down has nothing left to unsubscribe from.
            }
        }

        [HideFromIl2Cpp]
        public void OnItemStateChange(ePickupItemStatus status, pPickupPlacement placement, PlayerAgent playerAgent, bool isRecall)
        {
            SessionMarkIndex.OnItemStateChanged(m_item, status);
            if (status == ePickupItemStatus.PlacedInLevel)
            {
                IsPlacedInLevel = true;
            }
            else if (status == ePickupItemStatus.PickedUp)
            {
                if (!IsDiscovered)
                    IsDiscovered = true;
                IsPlacedInLevel = false;
            }
        }

        [HideFromIl2Cpp]
        public void OnItemCustomDataUpdate(pItemData_Custom custom)
        {
            SessionMarkIndex.OnItemCustomData(m_item, custom.ammo, custom.byteState);
            UpdateItemUsesLeft();

            if (m_itemSlot != InventorySlot.InLevelCarry)
                return;
            if (custom.byteState > 0) // HSU, CELL...
                AttemptInteract(eNavMarkerInteractionType.Hide);
        }

        [HideFromIl2Cpp]
        public override bool OnPlayerPing()
        {
            if (!IsPlacedInLevel)
            {
                AttemptInteract(eNavMarkerInteractionType.Hide);
                return true;
            }

            return base.OnPlayerPing();
        }

        [HideFromIl2Cpp]
        public override bool OnTerminalPing()
        {
            if (!IsPlacedInLevel)
            {
                AttemptInteract(eNavMarkerInteractionType.Hide);
                return true;
            }

            return base.OnTerminalPing();
        }

        /// <summary>
        /// The item's own display rule, unchanged: the zone of its own course node decides first, otherwise its own world
        /// distance. The session source is not consulted here at all - an item the session command alone lights has no other
        /// source and is written by the one periodic session pass, and an item the player discovered keeps exactly the rule it had
        /// before a command existed (the reported "a marked floor item is drawn across the level" case).
        /// </summary>
        [HideFromIl2Cpp]
        protected override void OnCustomUpdate()
        {
            if (!IsPlacedInLevel)
                return;

            if (SessionMarkOnlyDisplay)
                return;

            AIG_CourseNode node = CourseNode;
            AIG_CourseNode localNode = LocalPlayerAgent != null ? LocalPlayerAgent.CourseNode : null;
            if (node == null || node.m_zone == null || localNode == null || localNode.m_zone == null)
            {
                AttemptInteract(eNavMarkerInteractionType.Hide);
                return;
            }
            if (node.m_zone.ID == localNode.m_zone.ID)
            {
                AttemptInteract(eNavMarkerInteractionType.Show);
                return;
            }

            bool withinWorldDistance = Vector3.Distance(m_marker.TrackingTrans.position, LocalPlayerAgent.transform.position) <= m_markerVisibleWorldDistance;
            if (withinWorldDistance)
            {
                AttemptInteract(eNavMarkerInteractionType.Show);
                return;
            }
            AttemptInteract(eNavMarkerInteractionType.Hide);
        }

        [HideFromIl2Cpp]
        protected override void OnWorldUpdate()
        {
            if (!IsPlacedInLevel)
            {
                AttemptInteract(eNavMarkerInteractionType.Hide);
                return;
            }

            base.OnWorldUpdate();
        }

        [HideFromIl2Cpp]
        public override void OnPlayerCourseNodeChanged(AIG_CourseNode newNode)
        {
            if (!IsPlacedInLevel)
            {
                AttemptInteract(eNavMarkerInteractionType.Hide);
                return;
            }

            base.OnPlayerCourseNodeChanged(newNode);
        }

        [HideFromIl2Cpp]
        public override void OnPlayerZoneChanged(LG_Zone newZone)
        {
            if (!IsPlacedInLevel)
            {
                AttemptInteract(eNavMarkerInteractionType.Hide);
                return;
            }

            base.OnPlayerZoneChanged(newZone);
        }

        [HideFromIl2Cpp]
        public override void OnPlayerDimensionChanged(Dimension newDim)
        {
            if (!IsPlacedInLevel)
            {
                AttemptInteract(eNavMarkerInteractionType.Hide);
                return;
            }

            base.OnPlayerDimensionChanged(newDim);
        }

        [HideFromIl2Cpp]
        private void OnGameStateChanged(eGameStateName preState, eGameStateName nextState)
        {
            if (nextState == eGameStateName.InLevel)
            {
                UpdateItemUsesLeft();
            }
        }

        [HideFromIl2Cpp]
        private void UpdateItemUsesLeft()
        {
            if (m_itemShowUses)
            {
                m_itemUsesLeft = Mathf.FloorToInt(m_item.GetCustomData().ammo / m_itemCostOfBullet);
                UpdateMarkerTitle();
            }
        }

        [HideFromIl2Cpp]
        protected override void OnEnterDevMode()
        {
            switch (m_itemSlot)
            {
                case InventorySlot.InLevelCarry:
                    SuppressNativeMarker();
                    break;
            }

            base.OnEnterDevMode();
        }

        [HideFromIl2Cpp]
        protected override void OnExitDevMode()
        {
            switch (m_itemSlot)
            {
                case InventorySlot.InLevelCarry:
                    SuppressNativeMarker();
                    break;
            }

            base.OnExitDevMode();
        }

        [HideFromIl2Cpp]
        protected override void OnDevUpdate()
        {
            if (!IsPlacedInLevel)
            {
                AttemptInteract(eNavMarkerInteractionType.Hide);
                return;
            }

            if (m_markerForceVisibleTimer >= Clock.Time)
            {
                AttemptInteract(eNavMarkerInteractionType.Show);
                return;
            }

            UpdateMarkerTitle();

            if (LocalPlayerAgent == null || LocalPlayerAgent.CourseNode == null || CourseNode == null)
                return;

            switch (m_itemSlot)
            {
                case InventorySlot.InLevelCarry:
                    SuppressNativeMarker();
                    if (m_item.GetCustomData().byteState > 0) // HSU, CELL...
                    {
                        AttemptInteract(eNavMarkerInteractionType.Hide);
                        return;
                    }
                    if (!m_item.Cast<CarryItemPickup_Core>().IsInteractable)
                    {
                        AttemptInteract(eNavMarkerInteractionType.Hide);
                        return;
                    }
                    AttemptInteract(eNavMarkerInteractionType.Show);
                    return;
                case InventorySlot.ResourcePack:
                case InventorySlot.Consumable:
                    if (CourseNode.m_zone.ID == LocalPlayerAgent.CourseNode.m_zone.ID)
                    {
                        AttemptInteract(eNavMarkerInteractionType.Show);
                        return;
                    }
                    if (Vector3.Distance(m_item.transform.position, LocalPlayerAgent.transform.position) <= m_markerVisibleWorldDistance)
                    {
                        AttemptInteract(eNavMarkerInteractionType.Show);
                        return;
                    }
                    AttemptInteract(eNavMarkerInteractionType.Hide);
                    return;
                case InventorySlot.Pickup:
                case InventorySlot.InPocket:
                    bool isKey = m_item.TryCast<KeyItemPickup_Core>() != null;
                    if (!isKey)
                    {
                        if (CourseNode.m_zone.ID != LocalPlayerAgent.CourseNode.m_zone.ID)
                        {
                            AttemptInteract(eNavMarkerInteractionType.Hide);
                            return;
                        }
                    }
                    AttemptInteract(eNavMarkerInteractionType.Show);
                    return;
            }

            AttemptInteract(eNavMarkerInteractionType.Hide);
        }

        [HideFromIl2Cpp]
        protected override void CaptureToBuffer(eBufferType bufferType)
        {
            base.CaptureToBuffer(bufferType);

            m_buffers[bufferType] = new()
            {
                IsPlacedInLevel = IsPlacedInLevel
            };
        }

        [HideFromIl2Cpp]
        protected override void RecallBuffer(eBufferType bufferType)
        {
            base.RecallBuffer(bufferType);

            if (!m_buffers.TryGetValue(bufferType, out var state))
            {
                IsPlacedInLevel = m_item.internalSync.GetCurrentState().status == ePickupItemStatus.PlacedInLevel;
            }
            else
            {
                IsPlacedInLevel = state.IsPlacedInLevel;
            }

            if (!IsDiscovered && m_item.internalSync.GetCurrentState().placement.hasBeenPickedUp)
            {
                IsDiscovered = true;
            }
        }

        [HideFromIl2Cpp]
        protected override void ResetBuffer()
        {
            base.ResetBuffer();

            m_buffers.Clear();
        }

        [HideFromIl2Cpp]
        private bool IsPlacedInLevel
        {
            get => m_isPlacedInLevel;
            set
            {
                m_isPlacedInLevel = value;
                SuppressNativeMarker();
                if (!value) _restoreNative = false;
                if (!value)
                {
                    m_markerForceVisibleTimer = 0f;
                    if (m_marker.m_pingRoutine != null)
                    {
                        CoroutineManager.StopCoroutine(m_marker.m_pingRoutine);
                        m_marker.Scale(m_marker.m_pingObj, m_marker.m_pinStartScale, m_marker.m_pinStartScale, Color.white, Color.white, 0f);
                    }
                    AttemptInteract(eNavMarkerInteractionType.Hide);
                }
                else
                {
                    UpdateItemUsesLeft();
                    ForceUpdate();
                }
            }
        }

        [HideFromIl2Cpp]
        protected override void OnManualUpdate()
        {
            if (m_itemSlot == InventorySlot.InLevelCarry)
            {
                SuppressNativeMarker();

                UpdateMarkerTitle();

                if (m_item.GetCustomData().byteState > 0) // HSU, CELL...
                {
                    AttemptInteract(eNavMarkerInteractionType.Hide);
                    return;
                }

                if (!m_item.Cast<CarryItemPickup_Core>().IsInteractable)
                {
                    AttemptInteract(eNavMarkerInteractionType.Hide);
                    return;
                }
            }

            if (!IsPlacedInLevel)
            {
                AttemptInteract(eNavMarkerInteractionType.Hide);
                return;
            }

            AttemptInteract(eNavMarkerInteractionType.Show);
        }

        [HideFromIl2Cpp]
        protected override string MarkerTitle
        {
            get
            {
                if (ItemMarkerManager.DevMode)
                {
                    switch (m_itemSlot)
                    {
                        case InventorySlot.InLevelCarry:
                            if (!m_item.internalSync.GetCurrentState().placement.hasBeenPickedUp)
                                return $"<color=red>{Features.ItemMarker.Localization.GetById(1)}</color>\n{(IsDiscovered ? string.Empty : $"<color=red>{Features.ItemMarker.Localization.GetById(2)}</color>\n")}{m_markerTitle}";
                            else
                                return $"{(IsDiscovered ? string.Empty : $"<color=red>{Features.ItemMarker.Localization.GetById(2)}</color>\n")}{m_markerTitle}";
                        case InventorySlot.ResourcePack:
                        case InventorySlot.Consumable:
                            if (CourseNode != null && LocalPlayerAgent != null && LocalPlayerAgent.CourseNode != null && CourseNode.m_zone.ID != LocalPlayerAgent.CourseNode.m_zone.ID)
                            {
                                if (m_itemShowUses)
                                    return $"<color=red>{Features.ItemMarker.Localization.GetById(3)}</color>\n{(IsDiscovered ? string.Empty : $"<color=red>{Features.ItemMarker.Localization.GetById(2)}</color>\n")}{m_terminalItem?.TerminalItemKey ?? m_item.PublicName} ×{m_itemUsesLeft}";
                                else
                                    return $"<color=red>{Features.ItemMarker.Localization.GetById(3)}</color>\n{(IsDiscovered ? string.Empty : $"<color=red>{Features.ItemMarker.Localization.GetById(2)}</color>\n")}{m_terminalItem?.TerminalItemKey ?? m_item.PublicName}";
                            }
                            if (m_itemShowUses)
                                return $"{(IsDiscovered ? string.Empty : $"<color=red>{Features.ItemMarker.Localization.GetById(2)}</color>\n")}{m_terminalItem?.TerminalItemKey ?? m_item.PublicName} ×{m_itemUsesLeft}";
                            else
                                return $"{(IsDiscovered ? string.Empty : $"<color=red>{Features.ItemMarker.Localization.GetById(2)}</color>\n")}{m_terminalItem?.TerminalItemKey ?? m_item.PublicName}";
                        case InventorySlot.Pickup:
                        case InventorySlot.InPocket:
                            return m_terminalItem?.TerminalItemKey ?? m_item.PublicName;
                    }

                    return m_markerTitle;
                }

                switch (m_itemSlot)
                {
                    case InventorySlot.InLevelCarry:
                        if (!m_item.internalSync.GetCurrentState().placement.hasBeenPickedUp)
                            return $"<color=red>{Features.ItemMarker.Localization.GetById(1)}</color>\n{m_markerTitle}";
                        else
                            return m_markerTitle;
                    case InventorySlot.ResourcePack:
                    case InventorySlot.Consumable:
                        if (m_itemShowUses)
                            return $"{m_markerTitle} ×{m_itemUsesLeft}";
                        else
                            return m_markerTitle;
                    case InventorySlot.Pickup:
                    case InventorySlot.InPocket:
                        return m_terminalItem?.TerminalItemKey ?? m_item.PublicName;
                }

                return m_markerTitle;
            }
        }

        [HideFromIl2Cpp]
        public override AIG_CourseNode CourseNode => m_item.CourseNode;

        [HideFromIl2Cpp]
        public override bool AllowDiscoverScan => base.AllowDiscoverScan && m_item.container == null;

        /// <summary>The live item behind this marker; the session scan reads its container, its pickup state and its name.</summary>
        [HideFromIl2Cpp]
        internal override ItemInLevel SessionMarkItemSource => m_item;

        /// <summary>
        /// An item may be session-marked only while it is placed in the level, so a picked-up item follows the existing pickup
        /// rules and a put-back item becomes eligible again exactly the way the mod already treats it.
        /// </summary>
        [HideFromIl2Cpp]
        internal override bool SessionMarkEligible => IsPlacedInLevel && SessionMarkIndex.IsItemAvailable(m_item);

        private ItemInLevel m_item;

        // The delegate object this marker subscribed to the item's own sync, kept so OnDestroy can take exactly it back
        // (see UnsubscribeFromItemSync). Null when the item refused the marker before subscribing.
        private Action<ePickupItemStatus, pPickupPlacement, PlayerAgent, bool> m_syncStateHandler;
        private float m_itemCostOfBullet = 1f;
        private bool m_itemShowUses;
        private int m_itemUsesLeft;
        private InventorySlot m_itemSlot;

        private PlaceNavMarkerOnGO m_navMarkerPlacer;
        private bool m_isPlacedInLevel = true;

        private readonly List<SpriteRenderer> m_iconRenderers = new();

        /// <summary>
        /// <c>localPosition.y</c> every icon node of this marker had before this mod first wrote it, keyed by the node's
        /// instance id. <c>ItemInLevel_Marker.ApplyIconAnchor</c> always writes "baseline + current offset", so the offset can
        /// never accumulate; the snapshot is the only thing that is remembered across applies.
        /// <para>
        /// Lifetime: an entry is created only right before this mod writes a node and is removed again as soon as that node
        /// stops qualifying (game-owned sprite, unmeasured icon, another draw mode) - which is exactly what the icon-group
        /// release path does when it calls <c>ApplyIconSprite(null)</c> - and the whole map is cleared in <c>OnDestroy</c>.
        /// Within one live marker nothing destroys or re-creates the icon nodes (the icon holder and its style children belong
        /// to the game prefab and are never destroyed by this mod), so a reused instance id cannot inherit a baseline; a stale
        /// id can therefore only be left behind by a node that was destroyed together with this component.
        /// </para>
        /// </summary>
        private readonly Dictionary<int, float> m_iconLocalYBaselines = new();
        private readonly List<Sprite> m_nativeIconSprites = new();

        // Sprite this marker bound last (null while it runs a game owned icon); read back by a release to prove that
        // no renderer still shows the sprite of the group that is about to be destroyed.
        private Sprite m_appliedIconSprite;

        private readonly Dictionary<eBufferType, pItemInLevelMarkerState> m_buffers = new();

        public struct pItemInLevelMarkerState
        {
            public bool IsPlacedInLevel;
        }

        private static CustomSetting<Dictionary<uint, ItemInLevelMarkerDefinition>> ItemInLevelMarkerDefinitions = new("ItemInLevelMarkerDefinitions", new());

        /// <summary>
        /// Instance IDs of the markers whose icon renderers could not be proven detached during the last
        /// <see cref="ReleaseCustomIcons"/> call; empty when every renderer was rebound to a game owned sprite or
        /// cleared. <see cref="IconManager"/> reads it to decide whether the previous group may be destroyed.
        /// </summary>
        internal static readonly List<int> UnreleasedIconMarkerInstanceIds = new();

        public enum ItemMarkerTitleProviderType
        {
            PublicName,
            TerminalItemKey,
            Custom
        }

        private class ItemInLevelMarkerDefinition
        {
            public uint ItemID { get; set; } = 0U;
            public bool IgnoreThisItem { get; set; } = false;
            public string DataBlockName { get; set; } = string.Empty;
            public string PublicName { get; set; } = string.Empty;
            public string CustomTitle { get; set; } = string.Empty;
            public ItemMarkerTitleProviderType TitleType { get; set; } = ItemMarkerTitleProviderType.PublicName;
            public SColor Color { get; set; } = UnityEngine.Color.white.ToSColor();
            public ItemMarkerVisibleUpdateModeType VisibleUpdateMode { get; set; } = ItemMarkerVisibleUpdateModeType.Custom;
            public float VisibleWorldDistance { get; set; } = 30f;
            public int VisibleCourseNodeDistance { get; set; } = 1;
            public float Alpha { get; set; } = 0.9f;
            public float AlphaADS { get; set; } = 0.4f;
            public float PlayerPingFadeOutTime { get; set; } = 12f;
            public float TerminalPingFadeOutTime { get; set; } = 18f;
            public bool AlwaysShowTitle { get; set; } = false;
            public bool AlwaysShowDistance { get; set; } = false;
            public bool UseCustomIcon { get; set; } = false;
            public string CustomIconFileName { get; set; } = string.Empty;
        }
        
        [HideFromIl2Cpp]
        internal static void OnGameDataInitialized()
        {
            foreach (var block in ItemDataBlock.GetAllBlocks())
            {
                if (!ValidItemSlots.Contains(block.inventorySlot))
                    continue;

                if (!ItemInLevelMarkerDefinitions.Value.TryGetValue(block.persistentID, out var desc))
                {
                    desc = new()
                    {
                        ItemID = block.persistentID,
                        DataBlockName = block.name,
                        PublicName = block.publicName,
                        CustomTitle = block.publicName,
                        VisibleUpdateMode = GetDefaultUpdateModeForSlot(block.inventorySlot),
                        AlwaysShowTitle = block.inventorySlot == InventorySlot.InLevelCarry,
                        AlwaysShowDistance = block.inventorySlot == InventorySlot.InLevelCarry,
                        TitleType = block.inventorySlot switch
                        {
                            InventorySlot.InLevelCarry => ItemMarkerTitleProviderType.PublicName,
                            InventorySlot.InPocket or InventorySlot.Pickup => ItemMarkerTitleProviderType.TerminalItemKey,
                            _ => ItemMarkerTitleProviderType.PublicName
                        }
                    };
                    ItemInLevelMarkerDefinitions.Value[block.persistentID] = desc;
                }
                else
                {
                    desc.DataBlockName = block.name;
                    desc.ItemID = block.persistentID;
                    desc.PublicName = block.publicName;
                }
            }
        }

        [HideFromIl2Cpp]
        private static ItemMarkerVisibleUpdateModeType GetDefaultUpdateModeForSlot(InventorySlot slot)
        {
            return slot switch
            {
                InventorySlot.ResourcePack or InventorySlot.Consumable => ItemMarkerVisibleUpdateModeType.Custom,
                InventorySlot.InPocket or InventorySlot.Pickup => ItemMarkerVisibleUpdateModeType.Zone,
                InventorySlot.InLevelCarry => ItemMarkerVisibleUpdateModeType.Manual,
                _ => ItemMarkerVisibleUpdateModeType.World
            };
        }

        private static readonly InventorySlot[] ValidItemSlots = { InventorySlot.ResourcePack, InventorySlot.Consumable, InventorySlot.Pickup, InventorySlot.InPocket, InventorySlot.InLevelCarry };
        internal static readonly Dictionary<int, ItemInLevel_Marker> ItemInLevelMarkerLookup = new();
    }
}
