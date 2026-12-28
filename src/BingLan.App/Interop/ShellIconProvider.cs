using System.Buffers;
using System.ComponentModel;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using BingLan.Core.Models;
using BingLan.Core.Services;

namespace BingLan.App.Interop;

internal static class ShellIconProvider
{
    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct ShellFileInfo
    {
        public nint IconHandle;
        public int IconIndex;
        public uint Attributes;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 260)]
        public string DisplayName;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 80)]
        public string TypeName;
    }

    [DllImport("shell32.dll", CharSet = CharSet.Unicode)]
    private static extern nint SHGetFileInfo(
        string path,
        uint fileAttributes,
        out ShellFileInfo fileInfo,
        uint fileInfoSize,
        uint flags);

    [DllImport("shell32.dll", CharSet = CharSet.Unicode)]
    private static extern nint SHGetFileInfo(
        nint itemIdList,
        uint fileAttributes,
        out ShellFileInfo fileInfo,
        uint fileInfoSize,
        uint flags);

    [DllImport("user32.dll", EntryPoint = "LoadImageW", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern nint LoadImageW(
        nint hInst,
        string name,
        uint type,
        int cx,
        int cy,
        uint fuLoad);

    [DllImport("user32.dll", EntryPoint = "PrivateExtractIconsW", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern uint PrivateExtractIconsW(
        string fileName,
        int iconIndex,
        int cxIcon,
        int cyIcon,
        [Out] nint[] phicon,
        [Out] uint[] piconid,
        uint nIcons,
        uint flags);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern int MultiByteToWideChar(
        uint codePage,
        uint flags,
        byte[] multiByteStr,
        int cbMultiByte,
        [Out] char[]? wideCharStr,
        int cchWideChar);

    private const uint ImageIcon = 1;
    private const uint LrLoadFromFile = 0x0010;
    private const uint ShgfiIcon = 0x000000100;
    private const uint ShgfiLargeIcon = 0x000000000;
    private const int MaximumRenderedIconPixels = 128;
    private const int MaxSystemIconCacheEntries = 512;

    private static readonly object SystemIconCacheGate = new();
    private static readonly Dictionary<int, WeakReference<BitmapSource>> SystemIconCache = new();

    internal static int CachedSystemIconCount
    {
        get
        {
            lock (SystemIconCacheGate)
            {
                var live = 0;
                foreach (var entry in SystemIconCache.Values)
                {
                    if (entry.TryGetTarget(out _))
                    {
                        live++;
                    }
                }
                return live;
            }
        }
    }

    /// <summary>
    /// Clears the process-wide system image-list icon cache (e.g. after Explorer restarts).
    /// </summary>
    internal static void ClearIconCache()
    {
        lock (SystemIconCacheGate)
        {
            SystemIconCache.Clear();
        }
    }

    /// <summary>
    /// Evicts only the system image-list cache entry corresponding to <paramref name="path"/>
    /// so refreshing a single tile icon does not flush unrelated cached icons.
    /// </summary>
    internal static void InvalidateIconForPath(string path)
    {
        if (string.IsNullOrWhiteSpace(path))
        {
            return;
        }

        int? iconIndex = null;
        if (FileMappingService.IsShellEntry(path))
        {
            if (DockNativeMethods.SHParseDisplayName(path, 0, out var itemIdList, 0, out _) == 0 && itemIdList != 0)
            {
                try
                {
                    var result = SHGetFileInfo(
                        itemIdList,
                        0,
                        out var info,
                        (uint)Marshal.SizeOf<ShellFileInfo>(),
                        DockNativeMethods.ShgfiSysIconIndex | DockNativeMethods.ShgfiPidl);
                    if (result != 0)
                    {
                        iconIndex = info.IconIndex;
                    }
                }
                finally
                {
                    DockNativeMethods.ILFree(itemIdList);
                }
            }
        }
        else if (File.Exists(path) || Directory.Exists(path))
        {
            var result = SHGetFileInfo(
                path,
                0,
                out var info,
                (uint)Marshal.SizeOf<ShellFileInfo>(),
                DockNativeMethods.ShgfiSysIconIndex);
            if (result != 0)
            {
                iconIndex = info.IconIndex;
            }
        }

        if (iconIndex is { } index)
        {
            lock (SystemIconCacheGate)
            {
                SystemIconCache.Remove(index);
            }
        }
    }

    public static ImageSource? GetIcon(string path)
    {
        if (FileMappingService.IsShellEntry(path))
        {
            return GetShellNamespaceIcon(path);
        }

        if (!File.Exists(path) && !Directory.Exists(path))
        {
            return null;
        }

        if (Path.GetExtension(path).Equals(".url", StringComparison.OrdinalIgnoreCase))
        {
            // Steam games and many launchers create .url shortcuts whose IconFile points to
            // a local .ico/.exe. Windows Shell's .url icon handler is STA-only and often
            // fails on background MTA threads or after browser overrides; reading IconFile
            // directly returns the game's real icon reliably on any thread.
            if (TryGetInternetShortcutIcon(path) is { } shortcutIcon)
            {
                return shortcutIcon;
            }
        }

        var result = SHGetFileInfo(
            path,
            0,
            out var info,
            (uint)Marshal.SizeOf<ShellFileInfo>(),
            DockNativeMethods.ShgfiSysIconIndex);
        if (result != 0 && FromSystemImageList(info.IconIndex) is { } systemIcon)
        {
            return systemIcon;
        }

        var fallbackResult = SHGetFileInfo(
            path,
            0,
            out var fallbackInfo,
            (uint)Marshal.SizeOf<ShellFileInfo>(),
            ShgfiIcon | ShgfiLargeIcon);
        return fallbackResult != 0 && fallbackInfo.IconHandle != 0
            && ToImageSource(fallbackInfo.IconHandle) is { } fallbackIcon
            && !IsFullyTransparent(fallbackIcon)
            ? fallbackIcon
            : null;
    }

    private static ImageSource? TryGetInternetShortcutIcon(string urlPath)
    {
        try
        {
            var fileInfo = new FileInfo(urlPath);
            if (!fileInfo.Exists || fileInfo.Length == 0 || fileInfo.Length > InternetShortcutRules.MaximumShortcutBytes)
            {
                return null;
            }

            var bytes = File.ReadAllBytes(urlPath);
            var text = DecodeShortcutText(bytes);
            var parsed = InternetShortcutRules.ParseIconLocation(text, Path.GetDirectoryName(urlPath));
            if (parsed is not { } target)
            {
                return null;
            }

            var ext = Path.GetExtension(target.FilePath);
            if (ext.Equals(".png", StringComparison.OrdinalIgnoreCase)
                || ext.Equals(".jpg", StringComparison.OrdinalIgnoreCase)
                || ext.Equals(".jpeg", StringComparison.OrdinalIgnoreCase)
                || ext.Equals(".bmp", StringComparison.OrdinalIgnoreCase))
            {
                return LoadRasterImageFile(target.FilePath, MaximumRenderedIconPixels, cropToSquare: false);
            }

            return GetLocalIconResource(target.FilePath, target.Index);
        }
        catch
        {
            return null;
        }
    }

    internal static ImageSource? GetLocalIconResource(string path, int index)
    {
        if (!Path.IsPathFullyQualified(path)
            || path.StartsWith(@"\\", StringComparison.Ordinal)
            || path.StartsWith("//", StringComparison.Ordinal)
            || !File.Exists(path))
        {
            return null;
        }

        try
        {
            return Path.GetExtension(path).Equals(".ico", StringComparison.OrdinalIgnoreCase)
                ? TryLoadIconFile(path)
                : TryExtractIndexedIcon(path, index);
        }
        catch (Exception exception) when (exception is ArgumentException or InvalidOperationException
            or NotSupportedException or COMException or Win32Exception)
        {
            return null;
        }
    }

    private static string DecodeShortcutText(byte[] bytes)
    {
        if (bytes.Length >= 2 && bytes[0] == 0xFF && bytes[1] == 0xFE)
        {
            return Encoding.Unicode.GetString(bytes, 2, bytes.Length - 2);
        }
        if (bytes.Length >= 2 && bytes[0] == 0xFE && bytes[1] == 0xFF)
        {
            return Encoding.BigEndianUnicode.GetString(bytes, 2, bytes.Length - 2);
        }
        if (bytes.Length >= 3 && bytes[0] == 0xEF && bytes[1] == 0xBB && bytes[2] == 0xBF)
        {
            return Encoding.UTF8.GetString(bytes, 3, bytes.Length - 3);
        }

        try
        {
            return new UTF8Encoding(encoderShouldEmitUTF8Identifier: false, throwOnInvalidBytes: true)
                .GetString(bytes);
        }
        catch (DecoderFallbackException)
        {
            // Steam writes .url files under Chinese installation folders using the active
            // Windows ANSI code page (e.g. GBK / CP936); decode via CP_ACP (0).
            var needed = MultiByteToWideChar(0, 0, bytes, bytes.Length, null, 0);
            if (needed <= 0)
            {
                return Encoding.UTF8.GetString(bytes);
            }
            var chars = new char[needed];
            var written = MultiByteToWideChar(0, 0, bytes, bytes.Length, chars, chars.Length);
            return written > 0 ? new string(chars, 0, written) : Encoding.UTF8.GetString(bytes);
        }
    }

    private static ImageSource? TryLoadIconFile(string iconPath)
    {
        try
        {
            var bytes = File.ReadAllBytes(iconPath);
            using var stream = new MemoryStream(bytes, writable: false);
            var decoder = new IconBitmapDecoder(stream, BitmapCreateOptions.PreservePixelFormat, BitmapCacheOption.OnLoad);
            var bestFrame = decoder.Frames
                .OrderByDescending(frame => frame.PixelWidth * frame.PixelHeight)
                .ThenByDescending(frame => frame.Format.BitsPerPixel)
                .FirstOrDefault();
            if (bestFrame is not null && bestFrame.PixelWidth > 0 && bestFrame.PixelHeight > 0)
            {
                return NormalizeLoadedBitmap(bestFrame);
            }
        }
        catch
        {
            // Fall through to Win32 LoadImageW for non-standard .ico containers.
        }

        var handle = LoadImageW(0, iconPath, ImageIcon, MaximumRenderedIconPixels, MaximumRenderedIconPixels, LrLoadFromFile);
        if (handle == 0)
        {
            handle = LoadImageW(0, iconPath, ImageIcon, 0, 0, LrLoadFromFile);
        }
        return handle != 0 ? ToImageSource(handle) : null;
    }

    /// <summary>
    /// Reads an image file as a picture, scaled down during WIC decode so a huge photo never lands
    /// in memory at full size while wide banners and EXIF-rotated portrait photos keep crisp
    /// <paramref name="decodePixelWidth"/> resolution. Returns null when the file is not an image,
    /// is locked by another writer, or cannot be decoded.
    /// </summary>
    internal static ImageSource? LoadRasterImageFile(string imagePath, int decodePixelWidth, bool cropToSquare)
    {
        if (decodePixelWidth <= 0)
        {
            return null;
        }

        try
        {
            using var stream = new FileStream(imagePath, FileMode.Open, FileAccess.Read,
                FileShare.ReadWrite | FileShare.Delete);
            TryProbeRasterHeader(stream, out var rawWidth, out var rawHeight, out var exifOrientation);
            var (targetWidth, targetHeight) = ImageOrientationRules.ComputeDecodeDimensions(
                rawWidth,
                rawHeight,
                exifOrientation,
                decodePixelWidth,
                cropToSquare);
            if (targetWidth is null && targetHeight is null)
            {
                return null;
            }

            var bitmap = DecodeRasterBitmap(stream, targetWidth, targetHeight, rawWidth > 0 && rawHeight > 0);
            var upright = ApplyOrientation(bitmap, exifOrientation, materialize: !cropToSquare);
            return cropToSquare ? CenterSquare(upright) : upright;
        }
        catch
        {
            return null;
        }
    }

    private static BitmapImage DecodeRasterBitmap(
        Stream stream,
        int? targetWidth,
        int? targetHeight,
        bool retryIgnoringColorProfile)
    {
        try
        {
            return DecodeRasterBitmapCore(stream, targetWidth, targetHeight, BitmapCreateOptions.None);
        }
        catch when (retryIgnoringColorProfile && stream.CanSeek)
        {
            // Retry ignoring a malformed embedded ICC color profile before giving up on a valid raster file.
            return DecodeRasterBitmapCore(stream, targetWidth, targetHeight, BitmapCreateOptions.IgnoreColorProfile);
        }
    }

    private static BitmapImage DecodeRasterBitmapCore(
        Stream stream,
        int? targetWidth,
        int? targetHeight,
        BitmapCreateOptions createOptions)
    {
        stream.Position = 0;
        var bitmap = new BitmapImage();
        bitmap.BeginInit();
        bitmap.CreateOptions = createOptions;
        bitmap.CacheOption = BitmapCacheOption.OnLoad;
        if (targetWidth is { } dw)
        {
            bitmap.DecodePixelWidth = dw;
        }
        else if (targetHeight is { } dh)
        {
            bitmap.DecodePixelHeight = dh;
        }

        bitmap.StreamSource = stream;
        bitmap.EndInit();
        bitmap.Freeze();
        return bitmap;
    }

    // Probes pixel dimensions and EXIF orientation without decoding full-resolution image data.
    // Metadata errors are isolated from dimension probing so corrupt EXIF tags fall back to
    // upright orientation without discarding an otherwise decodable image.
    private static void TryProbeRasterHeader(
        Stream stream,
        out int rawWidth,
        out int rawHeight,
        out int? exifOrientation)
    {
        rawWidth = 0;
        rawHeight = 0;
        exifOrientation = null;
        try
        {
            stream.Position = 0;
            var decoder = BitmapDecoder.Create(stream, BitmapCreateOptions.DelayCreation, BitmapCacheOption.None);
            if (decoder.Frames.Count == 0)
            {
                return;
            }

            var frame = decoder.Frames[0];
            rawWidth = frame.PixelWidth;
            rawHeight = frame.PixelHeight;
            try
            {
                var query = decoder switch
                {
                    JpegBitmapDecoder => "/app1/ifd/{ushort=274}",
                    TiffBitmapDecoder => "/ifd/{ushort=274}",
                    _ => null
                };
                if (query is not null
                    && frame.Metadata is BitmapMetadata metadata
                    && metadata.ContainsQuery(query)
                    && metadata.GetQuery(query) is ushort orientation)
                {
                    exifOrientation = orientation;
                }
            }
            catch
            {
                // Corrupt or unsupported metadata falls back to upright orientation.
            }
        }
        catch
        {
            // Dimension probe failure falls back to target width decoding.
        }
    }

    private static BitmapSource ApplyOrientation(BitmapSource source, int? exifOrientation, bool materialize = false)
    {
        var orientation = ImageOrientationRules.FromExif(exifOrientation);
        if (orientation.IsUpright)
        {
            return source;
        }

        var transform = new TransformGroup();
        if (orientation.FlipHorizontal || orientation.FlipVertical)
        {
            transform.Children.Add(new ScaleTransform(orientation.FlipHorizontal ? -1 : 1, orientation.FlipVertical ? -1 : 1));
        }
        if (orientation.RotationDegrees != 0)
        {
            transform.Children.Add(new RotateTransform(orientation.RotationDegrees));
        }

        var turned = new TransformedBitmap(source, transform);
        turned.Freeze();
        if (!materialize || turned.PixelWidth <= 0 || turned.PixelHeight <= 0)
        {
            return turned;
        }

        return MaterializeRegion(turned, new Int32Rect(0, 0, turned.PixelWidth, turned.PixelHeight));
    }

    internal static BitmapSource CenterSquare(BitmapSource source)
    {
        var side = Math.Min(source.PixelWidth, source.PixelHeight);
        if (side <= 0 || source.PixelWidth == source.PixelHeight)
        {
            return source;
        }

        // A CroppedBitmap keeps the entire decoded source alive for as long as the tile is cached.
        var rect = new Int32Rect((source.PixelWidth - side) / 2, (source.PixelHeight - side) / 2, side, side);
        return MaterializeRegion(source, rect);
    }

    private static BitmapSource MaterializeRegion(BitmapSource source, Int32Rect rect)
    {
        if (rect.Width <= 0 || rect.Height <= 0)
        {
            return source;
        }

        var stride = checked((rect.Width * source.Format.BitsPerPixel + 7) / 8);
        var pixels = ArrayPool<byte>.Shared.Rent(checked(stride * rect.Height));
        try
        {
            source.CopyPixels(rect, pixels, stride, 0);
            var tile = BitmapSource.Create(
                rect.Width,
                rect.Height,
                source.DpiX,
                source.DpiY,
                source.Format,
                source.Palette,
                pixels,
                stride);
            tile.Freeze();
            return tile;
        }
        finally
        {
            ArrayPool<byte>.Shared.Return(pixels);
        }
    }

    private static ImageSource? TryExtractIndexedIcon(string modulePath, int iconIndex)
    {
        var icons = new nint[1];
        var ids = new uint[1];
        foreach (var size in new[] { MaximumRenderedIconPixels, 48 })
        {
            var extracted = PrivateExtractIconsW(modulePath, iconIndex, size, size, icons, ids, 1, 0);
            if (extracted > 0 && extracted != uint.MaxValue && icons[0] != 0)
            {
                return ToImageSource(icons[0]);
            }
        }
        return null;
    }

    private static BitmapSource NormalizeLoadedBitmap(BitmapSource frame)
    {
        BitmapSource result = new FormatConvertedBitmap(frame, PixelFormats.Pbgra32, null, 0);
        var maxSide = Math.Max(result.PixelWidth, result.PixelHeight);
        if (maxSide > MaximumRenderedIconPixels)
        {
            var scale = (double)MaximumRenderedIconPixels / maxSide;
            result = new TransformedBitmap(result, new ScaleTransform(scale, scale));
        }
        var materialized = new WriteableBitmap(result);
        materialized.Freeze();
        return materialized;
    }

    private static ImageSource? GetShellNamespaceIcon(string shellPath)
    {
        if (DockNativeMethods.SHParseDisplayName(shellPath, 0, out var itemIdList, 0, out _) != 0 || itemIdList == 0)
        {
            return null;
        }

        try
        {
            var result = SHGetFileInfo(
                itemIdList,
                0,
                out var info,
                (uint)Marshal.SizeOf<ShellFileInfo>(),
                DockNativeMethods.ShgfiSysIconIndex | DockNativeMethods.ShgfiPidl);
            return result != 0 ? FromSystemImageList(info.IconIndex) : null;
        }
        finally
        {
            DockNativeMethods.ILFree(itemIdList);
        }
    }

    // 卡片网格在高 DPI 下把图标画到 60+ 物理像素，SHGFI_LARGEICON 只有 32px 帧会被拉糊；
    // 优先取真正的高清帧；旧图标在 Jumbo 中可能只填左上角，其余是透明占位。
    // 按 sysIconIndex 缓存冻结后的位图，同类文件与文件夹共享同一份内存实例。
    internal static ImageSource? FromSystemImageList(int iconIndex)
    {
        lock (SystemIconCacheGate)
        {
            if (SystemIconCache.TryGetValue(iconIndex, out var cachedRef)
                && cachedRef.TryGetTarget(out var cached))
            {
                return cached;
            }
        }

        BitmapSource? jumboFallback = null;
        BitmapSource? resolved = null;
        foreach (var listSize in new[] { DockNativeMethods.ShilJumbo, DockNativeMethods.ShilExtraLarge })
        {
            if (DockNativeMethods.SHGetImageList(
                    listSize,
                    DockNativeMethods.ImageListId,
                    out var imageList) != 0
                || imageList == 0)
            {
                continue;
            }

            try
            {
                var iconHandle = DockNativeMethods.ImageList_GetIcon(
                    imageList,
                    iconIndex,
                    DockNativeMethods.IldTransparent);
                if (iconHandle != 0)
                {
                    if (listSize == DockNativeMethods.ShilJumbo)
                    {
                        var (source, isPlaceholder) = ExtractJumboOrDetectPlaceholder(iconHandle);
                        if (isPlaceholder)
                        {
                            jumboFallback = source;
                            continue;
                        }
                        resolved = source;
                        break;
                    }

                    resolved = ToImageSource(iconHandle);
                    break;
                }
            }
            finally
            {
                Marshal.Release(imageList);
            }
        }

        if (resolved is null && jumboFallback is not null)
        {
            resolved = jumboFallback.PixelWidth == JumboSize && jumboFallback.PixelHeight == JumboSize
                ? HalveJumbo(jumboFallback)
                : jumboFallback;
            if (!resolved.IsFrozen && resolved.CanFreeze)
            {
                resolved.Freeze();
            }
        }

        // 全透明的图不缓存：开机早期系统图像列表可能先给出空帧，缓存后该类型图标会一直空白。
        return resolved is not null && !IsFullyTransparent(resolved) ? GetOrStoreSystemIcon(iconIndex, resolved) : null;
    }

    private static bool IsFullyTransparent(BitmapSource source)
    {
        var rgba = new FormatConvertedBitmap(source, PixelFormats.Bgra32, null, 0);
        var stride = rgba.PixelWidth * 4;
        var byteCount = stride * rgba.PixelHeight;
        var pixels = ArrayPool<byte>.Shared.Rent(byteCount);
        try
        {
            rgba.CopyPixels(pixels, stride, 0);
            for (var offset = 3; offset < byteCount; offset += 4)
            {
                if (pixels[offset] != 0)
                {
                    return false;
                }
            }
            return true;
        }
        finally
        {
            ArrayPool<byte>.Shared.Return(pixels);
        }
    }

    private static BitmapSource GetOrStoreSystemIcon(int iconIndex, BitmapSource icon)
    {
        lock (SystemIconCacheGate)
        {
            if (SystemIconCache.TryGetValue(iconIndex, out var existingRef)
                && existingRef.TryGetTarget(out var existing))
            {
                return existing;
            }

            if (SystemIconCache.Count >= MaxSystemIconCacheEntries)
            {
                PruneDeadSystemIconEntriesLocked();
                if (SystemIconCache.Count >= MaxSystemIconCacheEntries)
                {
                    var evictKey = SystemIconCache.Keys.First();
                    SystemIconCache.Remove(evictKey);
                }
            }

            SystemIconCache[iconIndex] = new WeakReference<BitmapSource>(icon);
            return icon;
        }
    }

    private static void PruneDeadSystemIconEntriesLocked()
    {
        List<int>? deadKeys = null;
        foreach (var pair in SystemIconCache)
        {
            if (!pair.Value.TryGetTarget(out _))
            {
                deadKeys ??= [];
                deadKeys.Add(pair.Key);
            }
        }
        if (deadKeys is not null)
        {
            foreach (var key in deadKeys)
            {
                SystemIconCache.Remove(key);
            }
        }
    }

    // Decodes a Jumbo HICON once into a pooled buffer, checks the top-left-quarter placeholder
    // pattern BEFORE downsampling, and skips the 2×2 halving pass when falling back to ExtraLarge.
    private static (BitmapSource Source, bool IsPlaceholder) ExtractJumboOrDetectPlaceholder(nint iconHandle)
    {
        BitmapSource raw;
        try
        {
            raw = Imaging.CreateBitmapSourceFromHIcon(
                iconHandle,
                Int32Rect.Empty,
                BitmapSizeOptions.FromEmptyOptions());
        }
        finally
        {
            DockNativeMethods.DestroyIcon(iconHandle);
        }

        if (raw.PixelWidth != JumboSize || raw.PixelHeight != JumboSize)
        {
            var isPlaceholder = IsJumboPlaceholder(raw);
            raw.Freeze();
            return (raw, isPlaceholder);
        }

        var converted = new FormatConvertedBitmap(raw, PixelFormats.Pbgra32, null, 0);
        const int stride = JumboSize * 4;
        const int byteCount = stride * JumboSize;
        var pixels = ArrayPool<byte>.Shared.Rent(byteCount);
        try
        {
            converted.CopyPixels(pixels, stride, 0);
            if (IsTopLeftQuarterOnly(pixels, stride, JumboSize, JumboSize))
            {
                raw.Freeze();
                return (raw, true);
            }

            var halved = HalveJumboPixels(pixels, stride);
            halved.Freeze();
            return (halved, false);
        }
        finally
        {
            ArrayPool<byte>.Shared.Return(pixels);
        }
    }

    internal static bool IsJumboPlaceholder(BitmapSource source)
    {
        // 仅识别图案全部局限于左上四分之一区域的 Shell 占位帧；保留居中图案的原有留白。
        // 扫描限于系统 Jumbo 帧（256×256），不裁剪资源，也不扩大到任意用户图片。
        var rgba = new FormatConvertedBitmap(source, PixelFormats.Bgra32, null, 0);
        var width = rgba.PixelWidth;
        var height = rgba.PixelHeight;
        var stride = width * 4;
        var byteCount = stride * height;
        var pixels = ArrayPool<byte>.Shared.Rent(byteCount);
        try
        {
            rgba.CopyPixels(pixels, stride, 0);
            return IsTopLeftQuarterOnly(pixels, stride, width, height);
        }
        finally
        {
            ArrayPool<byte>.Shared.Return(pixels);
        }
    }

    private static bool IsTopLeftQuarterOnly(byte[] pixels, int stride, int width, int height)
    {
        var halfWidth = width / 2;
        var halfHeight = height / 2;
        for (var y = 0; y < height; y++)
        {
            var rowOffset = y * stride;
            var startX = y < halfHeight ? halfWidth : 0;
            for (var x = startX; x < width; x++)
            {
                if (pixels[rowOffset + x * 4 + 3] != 0)
                {
                    return false;
                }
            }
        }
        return true;
    }

    private static BitmapSource ToImageSource(nint iconHandle)
    {
        try
        {
            var source = Imaging.CreateBitmapSourceFromHIcon(
                iconHandle,
                Int32Rect.Empty,
                BitmapSizeOptions.FromEmptyOptions());
            var result = source.PixelWidth == JumboSize && source.PixelHeight == JumboSize
                ? HalveJumbo(source)
                : source;
            result.Freeze();
            return result;
        }
        finally
        {
            DockNativeMethods.DestroyIcon(iconHandle);
        }
    }

    private const int JumboSize = 256;

    // Icons are drawn at most ~43 DIP × 1.12 hover zoom (≈ 96 px at 200 % scaling), so
    // 128 px keeps every displayed size a downscale while holding a quarter of the memory.
    // A 2×2 average on premultiplied pixels is exact for halving and needs no UI thread.
    internal static BitmapSource HalveJumbo(BitmapSource source)
    {
        var converted = new FormatConvertedBitmap(source, PixelFormats.Pbgra32, null, 0);
        const int stride = JumboSize * 4;
        const int byteCount = stride * JumboSize;
        var pixels = ArrayPool<byte>.Shared.Rent(byteCount);
        try
        {
            converted.CopyPixels(pixels, stride, 0);
            return HalveJumboPixels(pixels, stride);
        }
        finally
        {
            ArrayPool<byte>.Shared.Return(pixels);
        }
    }

    private static BitmapSource HalveJumboPixels(byte[] pixels, int stride)
    {
        const int half = JumboSize / 2;
        const int halfStride = half * 4;
        const int outputByteCount = halfStride * half;
        var output = ArrayPool<byte>.Shared.Rent(outputByteCount);
        try
        {
            for (var y = 0; y < half; y++)
            {
                var top = y * 2 * stride;
                var bottom = top + stride;
                var targetRow = y * halfStride;
                for (var x = 0; x < half; x++)
                {
                    var left = x * 8;
                    var target = targetRow + x * 4;
                    for (var channel = 0; channel < 4; channel++)
                    {
                        var sum = pixels[top + left + channel] + pixels[top + left + 4 + channel]
                            + pixels[bottom + left + channel] + pixels[bottom + left + 4 + channel];
                        output[target + channel] = (byte)((sum + 2) / 4);
                    }
                }
            }
            return BitmapSource.Create(half, half, 96, 96, PixelFormats.Pbgra32, null, output, halfStride);
        }
        finally
        {
            ArrayPool<byte>.Shared.Return(output);
        }
    }
}
