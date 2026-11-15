using Xunit;

// Many test classes create and destroy a real Vulkan GraphicsDevice. Run in parallel, these
// race inside the Vulkan loader, which intermittently aborts the test process (SIGABRT) with
// "vkGetDeviceQueue: Invalid device [VUID-vkGetDeviceQueue-device-parameter]". Run serially.
[assembly: CollectionBehavior(DisableTestParallelization = true)]
