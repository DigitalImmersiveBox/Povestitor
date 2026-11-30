using System.Runtime.InteropServices;
using System.Text;

namespace Povestitor.Services;

/// <summary>
/// The graphics cards Whisper can use, asked of Vulkan (part of every graphics driver), in Vulkan's order, which is how
/// whisper.cpp numbers them. "Automatic" picks the separate (discrete) card with the most memory, then a built-in one,
/// else the processor; on many PCs card 0 is the slow built-in one, so a fixed 0 is not good enough.
/// </summary>
public static class GpuList
{
    public sealed record Gpu(int Index, string Name, bool Discrete, long MemoryBytes)
    {
        public string Short => Name.Replace("NVIDIA ", "").Replace("GeForce ", "").Replace("AMD ", "").Replace("(TM)", "").Replace("Graphics", "GPU").Trim();
    }

    private static List<Gpu>? _cache;

    public static List<Gpu> All()
    {
        if (_cache != null) return _cache;
        try { _cache = Enumerate(); }
        catch { _cache = new List<Gpu>(); }           // no Vulkan driver: the processor does the work
        return _cache;
    }

    /// <summary>The device to use: the listener's choice if it still exists, else the best card, else -1 for the processor.</summary>
    public static int Choose(int? preferred)
    {
        var gpus = All();
        if (preferred is { } p && (p < 0 || gpus.Any(g => g.Index == p))) return p;
        var best = gpus.OrderByDescending(g => g.Discrete).ThenByDescending(g => g.MemoryBytes).FirstOrDefault();
        return best?.Index ?? -1;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct InstanceCreateInfo
    {
        public int SType;
        public IntPtr Next;
        public uint Flags;
        public IntPtr ApplicationInfo;
        public uint LayerCount;
        public IntPtr Layers;
        public uint ExtensionCount;
        public IntPtr Extensions;
    }

    [DllImport("vulkan-1.dll")] private static extern int vkCreateInstance(ref InstanceCreateInfo info, IntPtr allocator, out IntPtr instance);
    [DllImport("vulkan-1.dll")] private static extern void vkDestroyInstance(IntPtr instance, IntPtr allocator);
    [DllImport("vulkan-1.dll")] private static extern int vkEnumeratePhysicalDevices(IntPtr instance, ref uint count, [Out] IntPtr[]? devices);
    [DllImport("vulkan-1.dll")] private static extern void vkGetPhysicalDeviceProperties(IntPtr device, IntPtr properties);
    [DllImport("vulkan-1.dll")] private static extern void vkGetPhysicalDeviceMemoryProperties(IntPtr device, IntPtr properties);

    private static List<Gpu> Enumerate()
    {
        var info = new InstanceCreateInfo { SType = 1 };       // VK_STRUCTURE_TYPE_INSTANCE_CREATE_INFO
        if (vkCreateInstance(ref info, IntPtr.Zero, out var instance) != 0) return new List<Gpu>();
        var props = Marshal.AllocHGlobal(1024);                // VkPhysicalDeviceProperties is about 820 bytes
        var memory = Marshal.AllocHGlobal(1024);               // VkPhysicalDeviceMemoryProperties is 520 bytes
        try
        {
            uint count = 0;
            vkEnumeratePhysicalDevices(instance, ref count, null);
            var devices = new IntPtr[count];
            vkEnumeratePhysicalDevices(instance, ref count, devices);
            var list = new List<Gpu>();
            for (var i = 0; i < count; i++)
            {
                vkGetPhysicalDeviceProperties(devices[i], props);
                var type = Marshal.ReadInt32(props, 16);         // 1 built-in, 2 discrete, 3 virtual, 4 processor
                var nameBytes = new byte[256];
                Marshal.Copy(props + 20, nameBytes, 0, 256);
                var name = Encoding.UTF8.GetString(nameBytes, 0, Math.Max(0, Array.IndexOf(nameBytes, (byte)0)));

                vkGetPhysicalDeviceMemoryProperties(devices[i], memory);
                long local = 0;
                var heaps = Marshal.ReadInt32(memory, 260);
                for (var h = 0; h < Math.Min(heaps, 16); h++)
                {
                    var heap = memory + 264 + h * 16;
                    if ((Marshal.ReadInt32(heap, 8) & 1) != 0) local += Marshal.ReadInt64(heap);   // device-local memory
                }
                if (type is 1 or 2) list.Add(new Gpu(i, name, type == 2, local));
            }
            return list;
        }
        finally
        {
            Marshal.FreeHGlobal(props);
            Marshal.FreeHGlobal(memory);
            vkDestroyInstance(instance, IntPtr.Zero);
        }
    }
}
