// offsets of one WMPF build, see frida/config/<platform>/addresses.<version>.json
export type HookConfig = {
    Version: number;
    LoadStartHookOffset: string;
    CDPFilterHookOffset: string;
    CastToJsonHookOffset?: string;
    CBORToJSONOffset?: string;
    // legacy layout: [launch config x3, remote debug config x2, scene]
    SceneOffsets?: number[];
    MiniAppConfigStructOffsets?: {
        LaunchConfigOffsets: number[];
        RemoteDebugConfigOffsets: number[];
        SceneOffset: number;
        WebSocketURLStringOffset: number;
        RemoteDebugModeOffset: number;
    };
    AppletStructOffsets?: {
        OwnerOffset: number;
        LaunchConfigOffsets: number[];
        SceneOffset: number;
        RemoteDebugModeOffset: number;
        WebSocketURLStringOffset: number;
        DebugStringOffset?: number;
    };
    // WMPF 26791+ layout: OnLoadStart obtains a launch config through an
    // additional indirection and delegates the actual guard check to a helper.
    ModernGuardLayout?: {
        IndexContainerOffset: number;
        ServerOffset?: number;
        ConfigChain: number[];
        RemoteDebugModeOffset: number;
        ScenePointerOffset: number;
        SceneValueOffset: number;
        SceneValue: number;
        WebSocketURLStringOffset: number;
        WebSocketURLStringPointerOffsetX: number;
    };
};

// runtime options passed from the host
export type HookOptions = {
    debugPort: number;
};
