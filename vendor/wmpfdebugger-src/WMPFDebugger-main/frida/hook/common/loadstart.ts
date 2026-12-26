import { HookConfig, HookOptions } from "./config";
import {
    readPointerChain,
    readStdString,
    writeStdString,
    writeStdStringShort,
} from "./memory";

// 1000: from issue #83 <-- will crash the process
// 1007: from issue #80
// 1008: from issue #53
// 1011: scan QR code
// 1012: recognize QR code from long-pressed image (issue #128)
// 1027: from issue #78
// 1035: from issue #78
// 1037: opened from another mini program
// 1053: from issue #25
// 1074: from issue #32
// 1145: from search
// 1178: from phone (issue #117)
// 1256: from recent
// 1260: from frequently used
// 1302: from services
// 1308: minigame?
const sceneNumberArray = [
    1005, 1007, 1008, 1011, 1012, 1027, 1035, 1037, 1053, 1074, 1145, 1178,
    1256, 1260, 1302, 1308,
];

const patchScene = (miniappScenePtr: NativePointer) => {
    const scene = miniappScenePtr.readInt();
    if (!sceneNumberArray.includes(scene)) {
        return false;
    }

    send(`[hook] scene: ${scene}`);
    send("[hook] hook scene condition -> 1101");
    miniappScenePtr.writeInt(1101);
    return true;
};

// logic is inlined in AppletIndexContainer::OnLoadStart (darwin >= 270416):
//   owner = *(this + OwnerOffset)
//   cfg   = *(*(owner + LaunchConfigOffsets[0]) + LaunchConfigOffsets[1])
//   if (debug && cfg->mode == 1 && cfg->scene == 1101 && !cfg->str440.empty())
//       StartRemoteDebug(...)   // connects to std::string @ owner + WebSocketURLStringOffset
const patchAppletConfig = (
    indexContainer: NativePointer,
    offsets: NonNullable<HookConfig["AppletStructOffsets"]>,
    options: HookOptions,
) => {
    const ownerPtr = indexContainer.add(offsets.OwnerOffset).readPointer();
    const launchConfigPtr = readPointerChain(
        ownerPtr,
        offsets.LaunchConfigOffsets,
    );
    if (launchConfigPtr.isNull()) {
        send("[hook] launch config is null, skipping");
        return;
    }

    if (offsets.DebugStringOffset !== undefined) {
        const debugStr = readStdString(
            launchConfigPtr.add(offsets.DebugStringOffset),
        );
        send(
            `[hook] launch config string@${offsets.DebugStringOffset}: ` +
                JSON.stringify(debugStr),
        );
    }
    const miniappScenePtr = launchConfigPtr.add(offsets.SceneOffset);
    if (!patchScene(miniappScenePtr)) {
        send(
            `[hook] scene ${miniappScenePtr.readInt()} not in whitelist, skipping`,
        );
        return;
    }

    const websocketUrl = `ws://localhost:${options.debugPort}`;
    const websocketUrlStringPtr = ownerPtr.add(
        offsets.WebSocketURLStringOffset,
    );
    send(
        `[hook] websocket url: ` +
            `${JSON.stringify(readStdString(websocketUrlStringPtr))} -> ${websocketUrl}`,
    );
    writeStdStringShort(websocketUrlStringPtr, websocketUrl);

    const remoteDebugModePtr = launchConfigPtr.add(
        offsets.RemoteDebugModeOffset,
    );
    send(`[hook] remote debug mode: ${remoteDebugModePtr.readInt()} -> 1`);
    remoteDebugModePtr.writeInt(1);
};

const patchMiniAppConfig = (
    indexContainer: NativePointer,
    config: HookConfig,
    options: HookOptions,
) => {
    if (config.ModernGuardLayout) {
        patchModernGuardLayout(indexContainer, config.ModernGuardLayout, options);
        return;
    }

    if (config.AppletStructOffsets) {
        patchAppletConfig(indexContainer, config.AppletStructOffsets, options);
        return;
    }

    // legacy scene config
    if (config.SceneOffsets) {
        const offsets = config.SceneOffsets;
        const remoteDebugConfigPtr = readPointerChain(
            indexContainer,
            offsets.slice(0, 5),
        );
        patchScene(remoteDebugConfigPtr.add(offsets[5]));
        return;
    }

    // later wmpf builds
    const offsets = config.MiniAppConfigStructOffsets!;
    const miniappLaunchConfigPtr = readPointerChain(
        indexContainer,
        offsets.LaunchConfigOffsets,
    );
    const remoteDebugConfigPtr = readPointerChain(
        miniappLaunchConfigPtr,
        offsets.RemoteDebugConfigOffsets,
    );
    if (!patchScene(remoteDebugConfigPtr.add(offsets.SceneOffset))) {
        return;
    }

    // setup the websocket back connection URL for new flue builds
    const websocketUrl = `ws://localhost:${options.debugPort}`;
    writeStdString(
        miniappLaunchConfigPtr.add(offsets.WebSocketURLStringOffset),
        websocketUrl,
    );
    send(`[hook] websocket url -> ${websocketUrl}`);

    const remoteDebugModePtr = remoteDebugConfigPtr.add(
        offsets.RemoteDebugModeOffset,
    );
    send(`[hook] remote debug mode: ${remoteDebugModePtr.readInt()} -> 1`);
    remoteDebugModePtr.writeInt(1);
};

// Keep allocated std::string buffers alive for the lifetime of the Frida script
// so JS GC never frees them while WeChatAppEx still holds pointers to them.
// Memory.alloc returns 16-byte-aligned memory (low 2 bits == 0), which matches
// protobuf TaggedStringPtr::kDefault so protobuf will not free them either.
const pinnedUrlStrings = new Map<string, NativePointer>();

const getPinnedUrlString = (value: string): NativePointer => {
    let ptrBuf = pinnedUrlStrings.get(value);
    if (ptrBuf === undefined) {
        ptrBuf = Memory.alloc(24);
        writeStdStringShort(ptrBuf, value);
        pinnedUrlStrings.set(value, ptrBuf);
    }
    return ptrBuf;
};

// WMPF 26791+: OnLoadStart resolves a config pointer through
// *(*(this + IndexContainerOffset) + ConfigChain...), then calls a helper
// which checks: mode == 1, *(*(cfg + ScenePointerOffset) + SceneValueOffset) == 0x44d,
// and non-empty TaggedStringPtr at cfg + WebSocketURLStringOffset.
// DevToolsWebSocketServer::Start reads the actual WebSocket URL from
// *(*(server + 8) + WebSocketURLStringPointerOffsetX) & ~3.
const patchModernGuardLayout = (
    indexContainer: NativePointer,
    offsets: NonNullable<HookConfig["ModernGuardLayout"]>,
    options: HookOptions,
) => {
    const ownerPtr = indexContainer.add(offsets.IndexContainerOffset).readPointer();
    if (ownerPtr.isNull()) {
        send("[hook] owner ptr is null, skipping");
        return;
    }

    const targets: NativePointer[] = [ownerPtr];
    if (offsets.ServerOffset !== undefined) {
        const serverPtr = ownerPtr.add(offsets.ServerOffset).readPointer();
        if (!serverPtr.isNull()) {
            const launchConfigPtr = serverPtr.add(8).readPointer();
            if (!launchConfigPtr.isNull() && !launchConfigPtr.equals(ownerPtr)) {
                targets.push(launchConfigPtr);
            }
        }
    }

    const configPtr = readPointerChain(ownerPtr, offsets.ConfigChain);
    if (configPtr.isNull()) {
        send("[hook] launch config is null, skipping");
        return;
    }

    const scenePtr = configPtr.add(offsets.ScenePointerOffset).readPointer();
    if (scenePtr.isNull()) {
        send("[hook] scene ptr is null, skipping");
        return;
    }

    const sceneValuePtr = scenePtr.add(offsets.SceneValueOffset);
    const currentScene = sceneValuePtr.readInt();
    if (currentScene !== offsets.SceneValue) {
        if (!patchScene(sceneValuePtr)) {
            send(`[hook] scene ${currentScene} not in whitelist, skipping`);
            return;
        }
        if (offsets.SceneValue !== 1101) {
            sceneValuePtr.writeInt(offsets.SceneValue);
        }
    }

    const websocketUrl = `ws://localhost:${options.debugPort}`;
    const urlStringPtr = getPinnedUrlString(websocketUrl);

    for (const targetOwner of targets) {
        targetOwner.add(offsets.WebSocketURLStringPointerOffsetX).writePointer(urlStringPtr);
        const targetConfig = targetOwner.equals(ownerPtr)
            ? configPtr
            : readPointerChain(targetOwner, offsets.ConfigChain);
        if (targetConfig.isNull()) continue;

        targetConfig.add(offsets.WebSocketURLStringOffset).writePointer(urlStringPtr);
        const modePtr = targetConfig.add(offsets.RemoteDebugModeOffset);
        send(`[hook] remote debug mode: ${modePtr.readInt()} -> 1`);
        modePtr.writeInt(1);

        if (!targetOwner.equals(ownerPtr)) {
            const targetScenePtr = targetConfig.add(offsets.ScenePointerOffset).readPointer();
            if (!targetScenePtr.isNull()) {
                targetScenePtr.add(offsets.SceneValueOffset).writeInt(offsets.SceneValue);
            }
        }
    }

    send(`[hook] modern guard layout patched, websocket url: ${websocketUrl}`);
};

// xref: AppletIndexContainer::OnLoadStart
export const patchOnLoadStart = (
    address: NativePointer,
    config: HookConfig,
    options: HookOptions,
) => {
    Interceptor.attach(address, {
        onEnter(args) {
            send(
                `[interceptor] AppletIndexContainer::OnLoadStart onEnter, ` +
                    `indexContainer.this: ${args[0]}`,
            );
            // write debug_flag to 0x1
            if (args[1].and(0xff).toInt32() !== 1) {
                args[1] = args[1].and(ptr("0xffffffffffffff00")).or(1);
            }
            patchMiniAppConfig(args[0], config, options);
        },
    });
};
