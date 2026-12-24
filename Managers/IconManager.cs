using System.Reflection;
using Hikaria.ItemMarker.Framework;
using Hikaria.ItemMarker.Handlers.Markers;
using UnityEngine;

namespace Hikaria.ItemMarker.Managers
{
    /// <summary>
    /// Loads the sprite set of one icon group (a folder under Assets/icons). Apart from the group selection and the
    /// live group switch this mirrors the upstream 1.1.0 loader: a sprite that cannot be resolved or decoded is
    /// skipped, and the marker then keeps the icon the game itself assigned.
    /// </summary>
    public static class IconManager
    {
        /// <summary>Looks up a configured sprite; the name may carry the extension, a different casing or a path.</summary>
        public static bool TryGetCustomIcon(string fileName, out Sprite sprite)
        {
            sprite = null;
            string key = IconSourceIndex.NormalizeKey(fileName);
            if (key == null)
                return false;

            return _customItemIconSprites.TryGetValue(key, out sprite) && sprite != null;
        }

        /// <summary>
        /// The icon group that is really loaded: the on-disk folder name, or the icon root label in root mode. <c>null</c>
        /// when no group could be loaded - a configuration that names a missing or illegal group loads nothing and every
        /// marker keeps the icon the game itself assigned, so this answer never claims a group that is not in use.
        /// </summary>
        public static string CurrentGroup => _currentGroup;

        /// <summary>
        /// The raw configuration value the current load was started with. The live compare uses it so a value that already
        /// failed to load is not applied (and every sprite re-created) a second time for the same file change.
        /// </summary>
        internal static string RequestedGroup => _requestedGroup;

        /// <summary>
        /// False when the configuration file carried no <c>[Icons] IconGroup</c> key for the current load, i.e. when the
        /// markers are deliberately on the game's own icon. The live compare needs it: <c>null</c> group + "no key" is a
        /// stable state that must not be re-applied, while a key that appears later must be.
        /// </summary>
        internal static bool RequestedGroupConfigured => _requestedGroupConfigured;
        /// <summary>
        /// True when <paramref name="sprite"/> is one of the sprites this loader created for the current group, i.e. a sprite
        /// whose visible body was measured and whose anchor is known. The marker side uses it to tell a custom icon from a
        /// game-owned fallback sprite, which this mod never measured and therefore never moves.
        /// </summary>
        internal static bool IsCustomIconSprite(Sprite sprite) => sprite != null && _spriteAnchors.ContainsKey(sprite);

        /// <summary>
        /// Visible-bottom anchor of one custom sprite, measured once when it was created. <c>false</c> for a game-owned
        /// sprite and for a custom sprite whose body could not be measured; the marker then applies no offset at all.
        /// </summary>
        internal static bool TryGetBottomAnchor(Sprite sprite, out IconBottomAnchorResult anchor)
        {
            anchor = default;
            return sprite != null && _spriteAnchors.TryGetValue(sprite, out anchor);
        }

        private static string _missingRoot;
        private static float _nextRetry;

        internal static void PollMissingGroup(float now)
        {
            if (_missingRoot == null || now < _nextRetry) return;
            _nextRetry = now + 2f;
            try
            {
                var resolved = IconGroupSelection.Resolve(_missingRoot, _requestedGroup);
                if (!resolved.Available || !Directory.EnumerateFiles(resolved.DirectoryPath, "*.png").Any()) return;
                Features.ItemMarker.RequestIconGroupReload(_requestedGroup);
            }
            catch (IOException) { }
            catch (UnauthorizedAccessException) { }
        }

        internal static void Init(string configuredGroup)
        {
            string iconsRoot = Path.Combine(Path.GetDirectoryName(Assembly.GetExecutingAssembly().Location) ?? string.Empty, "Assets", "icons");
            if (!Directory.Exists(iconsRoot))
                Directory.CreateDirectory(iconsRoot);
            IconGroupResolution selection = IconGroupSelection.Resolve(iconsRoot, configuredGroup);
            _missingRoot = selection.FallbackReason is IconGroupFallbackReason.DirectoryMissing or IconGroupFallbackReason.UnknownGroup
                ? iconsRoot : null;
            _nextRetry = 0f;
            if (!string.IsNullOrEmpty(selection.Diagnostic))
                Logs.LogWarning(selection.Diagnostic);
            ReleaseIcons();
            _requestedGroup = configuredGroup;
            // null (no key in the file) is not an empty value (the legal icon-root mode); only the former means "nothing configured".
            _requestedGroupConfigured = configuredGroup != null;

            if (selection.Available)
            {
                _currentGroup = selection.GroupName;
                LoadGroup(selection.DirectoryPath, selection.GroupName);
                return;
            }

            // The configured group cannot be used. Nothing is substituted - not the default group, not another shipped one
            // and not the group that was loaded before - so every marker keeps the icon the game itself assigned. Assigning
            // a group here would report a theme that is not on screen and would make the live compare think the request
            // had been answered.
            _currentGroup = null;
            Logs.LogWarning($"No icon group could be loaded from '{iconsRoot}'; every marker keeps the game marker icon.");
        }

        private static void LoadGroup(string directoryPath, string groupName)
        {
            IconSourceIndex index = IconSourceIndex.ForDirectory(directoryPath);
            string[] files = new string[index.Count];
            for (int position = 0; position < index.Count; position++)
                files[position] = index.Files[position];

            int loaded = 0;
            foreach (string fileFullName in files)
            {
                if (!index.TryResolve(fileFullName, out string path))
                    continue;

                if (!TryCreateSprite(path, groupName, out Sprite sprite))
                    continue;

                string fileName = Path.GetFileNameWithoutExtension(fileFullName);
                if (string.IsNullOrEmpty(fileName))
                    continue;

                // Both keys resolve, so a definition may be written with or without the ".png" extension.
                _customItemIconSprites[fileName] = sprite;
                _customItemIconSprites[fileName + IconSourceIndex.Extension] = sprite;
                loaded++;
            }

            Logs.LogInfo($"Icon group '{groupName}': loaded {loaded}/{files.Length} icons from {directoryPath}");
        }

        private static bool TryCreateSprite(string path, string groupLabel, out Sprite sprite)
        {
            sprite = null;
            string fileFullName = Path.GetFileName(path);
            string fileName = Path.GetFileNameWithoutExtension(path);
            Texture2D texture = null;
            try
            {
                byte[] bytes = File.ReadAllBytes(path);
                if (!PngProbe.TryReadSize(bytes, out _, out _))
                {
                    Logs.LogWarning($"Icon group '{groupLabel}' contains an unreadable PNG: {fileFullName}");
                    return false;
                }

                texture = new Texture2D(2, 2);
                if (!texture.LoadImage(bytes))
                {
                    Logs.LogWarning($"Icon group '{groupLabel}' contains an unreadable PNG: {fileFullName}");
                    DestroyTexture(texture);
                    return false;
                }

                texture.name = fileName;
                texture.hideFlags = HideFlags.HideAndDontSave;
                // Icon geometry: the pixels-per-unit is uniform on both axes and the rect stays the whole texture, so a
                // non-square icon keeps its rectangle / aspect ratio; nothing is cropped, resampled or recoloured and the PNG
                // file on disk is only ever read. The canvas normalisation maps the longest canvas side to 4 world units
                // (256 px group icons and 128 px root icons become the same size). On top of it the visible content of the
                // PNG is measured once, here, and fitted into the reference box the user measured at ~2 m
                // (IconContentNormalization): the same 256 px canvas with a 224x224, 224x208 or 224x176 opaque body then
                // draws the same visible body instead of 84 / 78 / 66 units. An unusable canvas follows the existing
                // skip-with-warning path; an icon that cannot be measured keeps the canvas normalisation with one warning.
                IconContentScaleOutcome contentOutcome = ContentScaleFor(groupLabel, fileFullName, bytes, texture.width, texture.height);
                float contentScale = contentOutcome.ContentScale;
                if (!IconSpriteGeometry.TryGetPixelsPerUnit(texture.width, texture.height, contentScale, out float pixelsPerUnit))
                {
                    Logs.LogWarning($"Icon group '{groupLabel}' contains an icon with an unusable canvas size ({texture.width}x{texture.height}): {fileFullName}");
                    DestroyTexture(texture);
                    texture = null;
                    return false;
                }

                // The sprite itself stays exactly as 1.1.1 built it: full texture rect, centred pivot. Fitting the visible
                // body down moved its bottom edge up by an icon-specific amount (the "icon floats above the item, each by a
                // different amount" report); that offset is applied by the marker, on the icon node, and only for renderers
                // that draw the sprite by its bounds (see IconAnchorPolicy). The measurement is stored with the sprite so the
                // marker never has to decode the PNG again and cannot drift from the sprite it belongs to.
                sprite = Sprite.Create(texture, new Rect(0f, 0f, texture.width, texture.height), new Vector2(0.5f, 0.5f), pixelsPerUnit);
                sprite.name = fileName;
                sprite.hideFlags = HideFlags.HideAndDontSave;
                IconBottomAnchor.TryGetAnchor(texture.width, texture.height, contentOutcome.Bounds, contentScale, out IconBottomAnchorResult anchor);
                _spriteAnchors[sprite] = anchor;
                _textureInstances.Add(texture);
                _spriteInstances.Add(sprite);
                return true;
            }
            catch (Exception ex)
            {
                Logs.LogWarning($"Failed to load icon '{Path.GetFileName(path)}' from group '{groupLabel}': {ex.Message}");
                DestroySprite(sprite);
                DestroyTexture(texture);
                sprite = null;
                return false;
            }
        }

        /// <summary>
        /// Content factor for one decoded icon: how much the sprite has to be scaled so that its visible (opaque) body fits
        /// the reference box the user measured on screen at ~2 m - 224/256 of the canvas in width and 176/256 in height,
        /// taken against the longest canvas edge so 128 px and 512 px canvases are treated the same. The measurement runs
        /// once per sprite, right here at creation, so nothing is scanned per frame and a group switch simply measures the
        /// new group. The value is baked into the sprite's pixels-per-unit, so it disappears with the sprite - there is no
        /// per-marker or per-group state that could leak into a later group.
        /// <para>
        /// The measurement is isolated in <see cref="IconContentNormalization.ResolveContentScale"/> (its own try/catch) and
        /// additionally guarded here, because creating the delegate below can already fail when the payload's decoder type
        /// cannot be loaded on this runtime. Any failure - a missing/failing <c>System.IO.Compression</c>, a corrupt stream,
        /// an unreadable variant - only degrades the factor to the canvas normalisation: the sprite is still created and the
        /// marker keeps the mod's icon instead of silently falling back to the game's own sprite. Each degraded case logs one
        /// warning per file, including the exception type when the measurement threw.
        /// </para>
        /// </summary>
        private static IconContentScaleOutcome ContentScaleFor(string groupLabel, string fileFullName, byte[] bytes, int width, int height)
        {
            IconContentScaleOutcome outcome;
            try
            {
                outcome = IconContentNormalization.ResolveContentScale(width, height, bytes, IconAlphaContentProbe.MeasureVisibleBounds);
            }
            catch (Exception ex)
            {
                // Nothing from the measurement path may reach the sprite creation below.
                Logs.LogWarning($"Icon group '{groupLabel}' could not measure the visible content of an icon ({ex.GetType().FullName}); it keeps the canvas normalisation: {fileFullName}");
                return new IconContentScaleOutcome(IconContentNormalization.CanvasOnlyContentScale, IconContentScaleResolution.MeasurementFailed, ex.GetType().FullName);
            }

            switch (outcome.Resolution)
            {
                case IconContentScaleResolution.Measured:
                    break;
                case IconContentScaleResolution.NoVisiblePixels:
                    Logs.LogWarning($"Icon group '{groupLabel}' contains a fully transparent PNG ({width}x{height}); it keeps the canvas normalisation: {fileFullName}");
                    break;
                case IconContentScaleResolution.Unsupported:
                    Logs.LogWarning($"Icon group '{groupLabel}' contains a PNG whose visible content cannot be measured (bit depth / colour type / tRNS / interlacing); it keeps the canvas normalisation: {fileFullName}");
                    break;
                case IconContentScaleResolution.Damaged:
                    Logs.LogWarning($"Icon group '{groupLabel}' contains a PNG whose visible content could not be decoded; it keeps the canvas normalisation: {fileFullName}");
                    break;
                case IconContentScaleResolution.MeasurementFailed:
                    Logs.LogWarning($"Icon group '{groupLabel}' could not measure the visible content of an icon ({outcome.FailureType}); it keeps the canvas normalisation: {fileFullName}");
                    break;
                default:
                    Logs.LogWarning($"Icon group '{groupLabel}' contains a PNG whose visible content does not describe its {width}x{height} canvas; it keeps the canvas normalisation: {fileFullName}");
                    break;
            }

            return outcome;
        }

        /// <summary>
        /// Destroys every sprite/texture of the previous group so a hot group switch cannot leak them. The placed
        /// markers are put back on a game owned icon first, so no renderer keeps a reference to a sprite that is
        /// destroyed below - even if the caller aborts before the new group is bound. A marker that cannot prove its
        /// detach keeps the old assets alive: the destruction is skipped and the marker is recorded in
        /// <see cref="RetainedReleaseMarkerInstanceIds"/> instead of destroying a still referenced sprite.
        /// </summary>
        private static void ReleaseIcons()
        {
            ItemInLevel_Marker.ReleaseCustomIcons();

            RetainedReleaseMarkerInstanceIds.Clear();
            if (ItemInLevel_Marker.UnreleasedIconMarkerInstanceIds.Count > 0)
            {
                // Proof failed: at least one renderer may still show a sprite of the current group. Nothing is
                // destroyed, the assets stay in the instance lists (a later release retries) and the markers that
                // blocked the release are kept as state.
                RetainedReleaseMarkerInstanceIds.AddRange(ItemInLevel_Marker.UnreleasedIconMarkerInstanceIds);
                _customItemIconSprites.Clear();
                Logs.LogWarning($"Icon group '{_currentGroup}' is kept loaded: {RetainedReleaseMarkerInstanceIds.Count} placed marker(s) could not be detached from its {_spriteInstances.Count} sprites and {_textureInstances.Count} textures (marker instance IDs: {string.Join(", ", RetainedReleaseMarkerInstanceIds)}).");
                return;
            }

            foreach (Sprite sprite in _spriteInstances)
                DestroySprite(sprite);
            _spriteAnchors.Clear();
            _spriteInstances.Clear();

            foreach (Texture2D texture in _textureInstances)
                DestroyTexture(texture);
            _textureInstances.Clear();

            _customItemIconSprites.Clear();
        }

        private static void DestroySprite(Sprite sprite)
        {
            if (sprite == null)
                return;
            try
            {
                UnityEngine.Object.Destroy(sprite);
            }
            catch (Exception ex)
            {
                Logs.LogDebug($"Could not destroy icon sprite '{sprite.name}': {ex.Message}");
            }
        }

        private static void DestroyTexture(Texture2D texture)
        {
            if (texture == null)
                return;
            try
            {
                UnityEngine.Object.Destroy(texture);
            }
            catch (Exception ex)
            {
                Logs.LogDebug($"Could not destroy icon texture '{texture.name}': {ex.Message}");
            }
        }

    // The group that is really loaded (see CurrentGroup) and the raw configuration value of the last Init. `null` group =
    // nothing loaded, so every marker keeps the game's own icon; _requestedGroupConfigured is false when the config file
    // carried no [Icons] IconGroup key for that load.
    private static string _currentGroup;
    private static string _requestedGroup;
    private static bool _requestedGroupConfigured;
    private static readonly Dictionary<string, Sprite> _customItemIconSprites = new(StringComparer.OrdinalIgnoreCase);
    private static readonly List<Sprite> _spriteInstances = new();

    /// <summary>
    /// Visible-bottom anchor per sprite of the current group (see <see cref="IconBottomAnchor"/>), filled at creation and
    /// dropped together with the sprites in <see cref="ReleaseIcons"/>, so a group switch cannot leak one measurement
    /// into the next group.
    /// </summary>
    private static readonly Dictionary<Sprite, IconBottomAnchorResult> _spriteAnchors = new();
        /// <summary>
        /// Markers that blocked the last release: their renderers may still reference the assets of the previous
        /// group, so those sprites/textures were kept alive instead of being destroyed.
        /// </summary>
        internal static readonly List<int> RetainedReleaseMarkerInstanceIds = new();

        private static readonly List<Texture2D> _textureInstances = new();
    }
}
