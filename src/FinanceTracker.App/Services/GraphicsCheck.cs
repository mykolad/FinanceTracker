using System.Runtime.InteropServices;

namespace FinanceTracker.App.Services;

/// <summary>What Windows says about the graphics card that the AI model would run on.</summary>
internal enum GraphicsSupport
{
    /// <summary>It can calculate with 16-bit numbers, which the graphics version of every model does.</summary>
    Able,

    /// <summary>There is one, such as a GeForce of the 10 series, but it can't.</summary>
    TooOld,

    /// <summary>Only what Windows draws with by itself.</summary>
    None,

    /// <summary>Windows gave no answer. The question that is asked after a download tells.</summary>
    Unknown,
}

/// <summary>
/// Asks Windows whether a graphics card can run the AI model, before gigabytes are downloaded for it. It is the same that WebGPU goes by
/// (Dawn's shader-f16): shader model 6.2 and 16-bit operations in Direct3D 12. A card that lacks them still loads the model and
/// fails at the first question.
/// </summary>
internal static unsafe class GraphicsCheck
{
    private const int NotFound = unchecked((int)0x887A0002), Unsupported = unchecked((int)0x887A0004);
    // Windows' own adapter, which draws with the processor. It isn't always marked as software, such as in a virtual machine.
    private const uint IsSoftware = 2, Microsoft = 0x1414;
    // DXGI_GPU_PREFERENCE_HIGH_PERFORMANCE
    private const int HighPerformance = 2;
    private const int FeatureLevel11 = 0xB000, ShaderModel62 = 0x62;

    // D3D12_FEATURE_SHADER_MODEL and D3D12_FEATURE_D3D12_OPTIONS4.
    private const int ShaderModelFeature = 7, Options4Feature = 23;

    // Where the methods are in the tables of IUnknown, IDXGIFactory6, IDXGIAdapter1 and ID3D12Device.
    private const int Release = 2, EnumAdapterByGpuPreference = 29, GetDesc1 = 10, CheckFeatureSupport = 13;

    /// <summary>
    /// With more than one card, it is the fastest that counts: WebGPU takes that one, and Foundry Local offers no other choice. One that is built into
    /// the processor can often do what an older card next to it can't, and that helps nobody.
    /// </summary>
    /// <param name="note">Told what each card can, for the problem report.</param>
    public static GraphicsSupport Look(Action<string> note)
    {
#if DEBUG
        // For screenshots, and to try both ways on any PC.
        if (Environment.GetEnvironmentVariable("FINANCETRACKER_SIMULATE_GRAPHICS") is { Length: > 0 } simulated)
            return Enum.Parse<GraphicsSupport>(simulated, ignoreCase: true);
#endif
        try
        {
            return LookAtCards(note);
        }
        catch (Exception ex) when (ex is DllNotFoundException or EntryPointNotFoundException)
        {
            return GraphicsSupport.Unknown;
        }
    }

    private static GraphicsSupport LookAtCards(Action<string> note)
    {
        var factoryId = new Guid("c1b6694f-ff09-44a9-b03c-77900a0a1d17");
        if (CreateDXGIFactory1(in factoryId, out var factory) < 0)
            return GraphicsSupport.Unknown;
        try
        {
            GraphicsSupport? fastest = null;
            var adapterId = new Guid("29038f61-3839-4626-91fd-086879011a05");
            for (var i = 0u; ; i++)
            {
                nint adapter;
                var result = ((delegate* unmanaged[Stdcall]<nint, uint, int, Guid*, nint*, int>)Method(factory, EnumAdapterByGpuPreference))(factory, i, HighPerformance, &adapterId, &adapter);
                if (result == NotFound)
                    return fastest ?? GraphicsSupport.None;
                if (result < 0)
                    return fastest ?? GraphicsSupport.Unknown;
                try
                {
                    var card = LookAt(adapter, out var name);
                    note($"Graphics card {i + 1} for AI: {name}, {card}");
                    if (card != GraphicsSupport.None)
                        fastest ??= card;
                }
                finally
                {
                    Free(adapter);
                }
            }
        }
        finally
        {
            Free(factory);
        }
    }

    private static GraphicsSupport LookAt(nint adapter, out string name)
    {
        name = "";
        AdapterDescription about;
        if (((delegate* unmanaged[Stdcall]<nint, AdapterDescription*, int>)Method(adapter, GetDesc1))(adapter, &about) < 0)
            return GraphicsSupport.Unknown;
        name = new string(about.Name);
        if ((about.Flags & IsSoftware) != 0 || about.Vendor == Microsoft)
            return GraphicsSupport.None;
        var deviceId = new Guid("189819f1-1db6-4b57-be54-1821339b85f7");
        var created = D3D12CreateDevice(adapter, FeatureLevel11, in deviceId, out var device);
        // Anything else can pass, such as a driver that is just being updated.
        if (created < 0)
            return created == Unsupported ? GraphicsSupport.TooOld : GraphicsSupport.Unknown;
        try
        {
            var check = (delegate* unmanaged[Stdcall]<nint, int, void*, uint, int>)Method(device, CheckFeatureSupport);
            // Asked as "up to this one", and lowered to what the card has.
            var shaderModel = ShaderModel62;
            Options4 options;
            if (check(device, ShaderModelFeature, &shaderModel, sizeof(int)) < 0 || check(device, Options4Feature, &options, (uint)sizeof(Options4)) < 0)
                return GraphicsSupport.Unknown;
            return shaderModel >= ShaderModel62 && options.Has16BitOperations != 0 ? GraphicsSupport.Able : GraphicsSupport.TooOld;
        }
        finally
        {
            Free(device);
        }
    }

    private static void* Method(nint instance, int index) => (*(void***)instance)[index];

    private static void Free(nint instance) => ((delegate* unmanaged[Stdcall]<nint, uint>)Method(instance, Release))(instance);

    // DXGI_ADAPTER_DESC1
    [StructLayout(LayoutKind.Sequential)]
    private struct AdapterDescription
    {
        public fixed char Name[128];
        public uint Vendor, Device, SubSystem, Revision;
        public nuint VideoMemory, SystemMemory, SharedMemory;
        public uint LuidLow;
        public int LuidHigh;
        public uint Flags;
    }

    // D3D12_FEATURE_DATA_D3D12_OPTIONS4
    [StructLayout(LayoutKind.Sequential)]
    private struct Options4
    {
        public int AlignedTextures, SharedResources, Has16BitOperations;
    }

    [DllImport("dxgi.dll", ExactSpelling = true)]
    private static extern int CreateDXGIFactory1(in Guid id, out nint factory);

    [DllImport("d3d12.dll", ExactSpelling = true)]
    private static extern int D3D12CreateDevice(nint adapter, int minimumFeatureLevel, in Guid id, out nint device);
}
