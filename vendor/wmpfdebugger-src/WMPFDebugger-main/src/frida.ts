import { promises as fs } from "node:fs";
import path from "node:path";
import { isSea } from "node:sea";
import * as frida from "frida";

import { platform } from "./platform";
import { WmpfProcessInfo } from "./platform/types";
import { CliOptions } from "./cli";
import { Logger } from "./logger";
import { load_resources, HookConfig, Resources } from "./resources";

const saveDetectedConfig = async (
    config: HookConfig,
    logger: Logger,
): Promise<void> => {
    if (isSea()) {
        return;
    }
    try {
        const configDir = path.join(
            __dirname,
            "..",
            "frida",
            "config",
            process.platform,
        );
        await fs.mkdir(configDir, { recursive: true });
        const target = path.join(configDir, `addresses.${config.Version}.json`);
        const tmp = `${target}.tmp`;
        await fs.writeFile(tmp, `${JSON.stringify(config, null, 4)}\n`, "utf8");
        await fs.rename(tmp, target);
        logger.info(`[frida] cached auto-detected config: ${target}`);
    } catch (e) {
        logger.info(
            `[frida] could not cache auto-detected config: ${e instanceof Error ? e.message : String(e)}`,
        );
    }
};

const autoDetectConfig = async (
    session: frida.Session,
    detectorContent: string | undefined,
    wmpfVersion: number,
): Promise<HookConfig> => {
    if (detectorContent === undefined) {
        throw new Error("[frida] auto-detect script not found");
    }

    const detector = await session.createScript(detectorContent);
    const detectedConfig = new Promise<Omit<HookConfig, "Version">>(
        (resolve, reject) => {
            detector.message.connect((message: frida.Message) => {
                if (message.type === "error") {
                    reject(
                        new Error(
                            `[frida] auto-detect failed: ${message.description}`,
                        ),
                    );
                    return;
                }

                const payload = message.payload as {
                    type?: string;
                    config?: Omit<HookConfig, "Version">;
                    error?: string;
                };
                if (payload.type === "wmpf-offsets" && payload.config) {
                    resolve(payload.config);
                } else if (payload.type === "wmpf-offsets-error") {
                    reject(
                        new Error(
                            `[frida] auto-detect failed: ${payload.error ?? "unknown error"}`,
                        ),
                    );
                }
            });
        },
    );

    try {
        await detector.load();
        return { Version: wmpfVersion, ...(await detectedConfig) };
    } finally {
        await detector.unload();
    }
};

type WmpfSession = {
    session: frida.Session;
    pid: number;
    version: number;
};

type WmpfManager = {
    readonly pid: number;
    readonly version: number;
    readonly sessions: WmpfSession[];
    detach: () => Promise<void>;
};

const listWmpfProcesses = async (): Promise<WmpfProcessInfo[]> => {
    if (platform.findWmpfProcesses) {
        const processes = await platform.findWmpfProcesses();
        if (processes.length > 0) {
            return processes;
        }
    }
    return [await platform.findWmpfProcess()];
};

const attachWmpf = async (
    options: CliOptions,
    logger: Logger,
    resources: Resources,
    info: WmpfProcessInfo,
): Promise<WmpfSession> => {
    const localDevice = await frida.getLocalDevice();
    const session = await localDevice.attach(info.pid);
    try {
        let config: HookConfig;
        if (options.autoDetect) {
            logger.info(
                `[frida] auto-detecting hook offsets for pid ${info.pid}...`,
            );
            config = await autoDetectConfig(
                session,
                resources.autodetect,
                info.version,
            );
            logger.info(
                `[frida] detected hook offsets: ${JSON.stringify(config)}`,
            );
        } else {
            config = resources.configs[info.version];
            if (config === undefined) {
                if (resources.autodetect === undefined) {
                    throw new Error(
                        `[frida] version config not found: ${info.version}`,
                    );
                }
                logger.info(
                    `[frida] version config not found for ${info.version} (pid ${info.pid}), auto-detecting hook offsets...`,
                );
                config = await autoDetectConfig(
                    session,
                    resources.autodetect,
                    info.version,
                );
                logger.info(
                    `[frida] detected hook offsets for ${info.version}: ${JSON.stringify(config)}`,
                );
                resources.configs[info.version] = config;
                await saveDetectedConfig(config, logger);
            }
        }

        // load script
        const script = await session.createScript(resources.hook);
        script.message.connect((message: frida.Message) => {
            if (message.type === "error") {
                logger.error("[frida client]", message);
                return;
            }

            logger.frida_debug("[frida client]", message.payload);
        });
        await script.load();
        await script.exports.install(config, { debugPort: options.debugPort });
        logger.info(
            `[frida] script loaded, WMPF version: ${info.version}, pid: ${info.pid}`,
        );
        logger.info(`[frida] you can now open any miniapps`);
        return { session, pid: info.pid, version: info.version };
    } catch (error) {
        await session.detach().catch(() => {});
        throw error;
    }
};

const start_frida = async (
    options: CliOptions,
    logger: Logger,
): Promise<WmpfManager> => {
    const resources = await load_resources();
    const sessions = new Map<number, WmpfSession>();
    const unsupported = new Set<number>();
    const failedAutoDetectVersions = new Set<number>();
    const lastAttempt = new Map<number, number>();
    let closing = false;
    let scanning = false;

    const scan = async (): Promise<void> => {
        if (closing || scanning) return;
        scanning = true;
        try {
            let processes: WmpfProcessInfo[];
            try {
                processes = await listWmpfProcesses();
            } catch (error) {
                logger.main_debug(
                    `[frida] waiting for WeChatAppEx.exe browser process: ${error}`,
                );
                return;
            }
            for (const info of processes) {
                if (closing) return;
                if (
                    sessions.has(info.pid) ||
                    unsupported.has(info.pid) ||
                    failedAutoDetectVersions.has(info.version)
                ) {
                    continue;
                }
                if (
                    !options.autoDetect &&
                    resources.configs[info.version] === undefined &&
                    resources.autodetect === undefined
                ) {
                    unsupported.add(info.pid);
                    logger.error(
                        `[frida] version config not found: ${info.version} (pid ${info.pid})`,
                    );
                    continue;
                }
                const now = Date.now();
                if (now - (lastAttempt.get(info.pid) ?? 0) < 2000) {
                    continue;
                }
                lastAttempt.set(info.pid, now);
                const neededAutoDetect =
                    options.autoDetect ||
                    resources.configs[info.version] === undefined;
                try {
                    const attached = await attachWmpf(
                        options,
                        logger,
                        resources,
                        info,
                    );
                    if (closing) {
                        await attached.session.detach().catch(() => {});
                        return;
                    }
                    sessions.set(info.pid, attached);
                    // Some frida versions do not expose EventEmitter methods on
                    // Session. Keeping the session in the map is harmless; a
                    // dead process will simply fail future attaches.
                } catch (error) {
                    if (
                        neededAutoDetect &&
                        error instanceof Error &&
                        error.message.includes("auto-detect failed")
                    ) {
                        failedAutoDetectVersions.add(info.version);
                    }
                    logger.error(
                        `[frida] attach failed (pid ${info.pid}):`,
                        error,
                    );
                }
            }
        } finally {
            scanning = false;
        }
    };

    let loggedWaiting = false;
    await scan();
    while (!closing && sessions.size === 0) {
        if (!loggedWaiting) {
            logger.info(
                `[frida] waiting for a WeChatAppEx.exe browser process; open WeChat and a mini program`,
            );
            loggedWaiting = true;
        }
        await new Promise((resolve) => setTimeout(resolve, 1000));
        await scan();
    }

    const timer = setInterval(() => {
        void scan();
    }, 1000);
    if (typeof timer.unref === "function") {
        timer.unref();
    }

    return {
        get pid() {
            const first = sessions.values().next().value as
                | WmpfSession
                | undefined;
            return first?.pid ?? 0;
        },
        get version() {
            const first = sessions.values().next().value as
                | WmpfSession
                | undefined;
            return first?.version ?? 0;
        },
        get sessions() {
            return Array.from(sessions.values());
        },
        detach: async () => {
            closing = true;
            clearInterval(timer);
            const attached = Array.from(sessions.values());
            sessions.clear();
            await Promise.all(
                attached.map((item) =>
                    item.session.detach().catch(() => {}),
                ),
            );
        },
    };
};

export { WmpfSession, WmpfManager, start_frida };
