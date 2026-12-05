using System.Runtime.InteropServices;
using Freehand.Abstractions;

namespace Freehand.Platform.Windows;

/// <summary>
/// Asks the Vulkan loader installed with the graphics driver for a discrete GPU: the same device
/// type the GPU speech runtime requires. The loader is unloaded again afterwards.
/// </summary>
public sealed class VulkanDiscreteGpuProbe : IDiscreteGpuProbe
{
    private const int DiscreteGpu = 2; // VK_PHYSICAL_DEVICE_TYPE_DISCRETE_GPU
    private const int DeviceTypeOffset = 16; // apiVersion, driverVersion, vendorID, deviceID, then deviceType.

    /// <inheritdoc />
    public bool IsPresent()
    {
        if (!NativeLibrary.TryLoad("vulkan-1.dll", typeof(VulkanDiscreteGpuProbe).Assembly, DllImportSearchPath.System32, out var library)) return false;
        try
        {
            var create = Export<CreateInstance>(library, "vkCreateInstance");
            var destroy = Export<DestroyInstance>(library, "vkDestroyInstance");
            var enumerate = Export<EnumeratePhysicalDevices>(library, "vkEnumeratePhysicalDevices");
            var properties = Export<GetPhysicalDeviceProperties>(library, "vkGetPhysicalDeviceProperties");
            var info = new InstanceCreateInfo { Type = 1 }; // VK_STRUCTURE_TYPE_INSTANCE_CREATE_INFO
            if (create(ref info, IntPtr.Zero, out var instance) != 0) return false;
            try
            {
                uint count = 0;
                if (enumerate(instance, ref count, null) != 0 || count == 0) return false;
                var devices = new IntPtr[count];
                if (enumerate(instance, ref count, devices) < 0) return false;
                var buffer = new byte[1024]; // VkPhysicalDeviceProperties is 824 bytes.
                return devices.Take((int)count).Any(device =>
                {
                    properties(device, buffer);
                    return BitConverter.ToInt32(buffer, DeviceTypeOffset) == DiscreteGpu;
                });
            }
            finally { destroy(instance, IntPtr.Zero); }
        }
        finally { NativeLibrary.Free(library); }
    }

    private static T Export<T>(IntPtr library, string name) where T : Delegate =>
        Marshal.GetDelegateForFunctionPointer<T>(NativeLibrary.GetExport(library, name));

    [StructLayout(LayoutKind.Sequential)]
    private struct InstanceCreateInfo
    {
        public uint Type;
        public IntPtr Next;
        public uint Flags;
        public IntPtr ApplicationInfo;
        public uint LayerCount;
        public IntPtr Layers;
        public uint ExtensionCount;
        public IntPtr Extensions;
    }

    [UnmanagedFunctionPointer(CallingConvention.Winapi)] private delegate int CreateInstance(ref InstanceCreateInfo info, IntPtr allocator, out IntPtr instance);
    [UnmanagedFunctionPointer(CallingConvention.Winapi)] private delegate void DestroyInstance(IntPtr instance, IntPtr allocator);
    [UnmanagedFunctionPointer(CallingConvention.Winapi)] private delegate int EnumeratePhysicalDevices(IntPtr instance, ref uint count, [Out] IntPtr[]? devices);
    [UnmanagedFunctionPointer(CallingConvention.Winapi)] private delegate void GetPhysicalDeviceProperties(IntPtr device, [Out] byte[] properties);
}
