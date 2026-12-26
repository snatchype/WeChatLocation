import { IPlatform, WmpfProcessInfo } from "./types";
import * as frida from "frida"

export class WindowsPlatform implements IPlatform {
    async findWmpfProcesses(): Promise<WmpfProcessInfo[]> {
        const localDevice = await frida.getLocalDevice();
        const processes = await localDevice.enumerateProcesses({
            scope: frida.Scope.Metadata,
        });
        const result: WmpfProcessInfo[] = [];
        const seen = new Set<number>();
        for (const process of processes) {
            if (process.name !== "WeChatAppEx.exe") continue;
            const argv = (process.parameters.argv as Array<string> | undefined) ?? [];
            // Skip renderer, GPU, network and utility helper processes. The
            // browser process is the one without --type=.
            if (argv.some((arg) => arg.startsWith("--type="))) continue;
            if (seen.has(process.pid)) continue;
            const flueArg = argv.find((arg) =>
                arg.startsWith("--flue-runtime-dir"),
            );
            const matchPath =
                flueArg ??
                (process.parameters.path as string | undefined);
            const matches = matchPath ? matchPath.match(/\d+/g) : null;
            const version = matches ? Number(matches[matches.length - 1]) : 0;
            if (version === 0) continue;
            seen.add(process.pid);
            result.push({ pid: process.pid, version });
        }
        return result;
    }

    async findWmpfProcess(): Promise<WmpfProcessInfo> {
        const localDevice = await frida.getLocalDevice();
        const processes = await localDevice.enumerateProcesses({
            scope: frida.Scope.Metadata,
        });
        const wmpfProcesses = processes.filter(
            (process) => process.name === "WeChatAppEx.exe",
        );
        const wmpfPids = wmpfProcesses.map((p) =>
            p.parameters.ppid !== undefined
                ? Number(p.parameters.ppid)
                : 0,
        );

        // find the parent process
        const wmpfPid = wmpfPids
            .sort(
                (a, b) =>
                    wmpfPids.filter((v) => v === a).length -
                    wmpfPids.filter((v) => v === b).length,
            )
            .pop();
        if (wmpfPid === undefined) {
            throw new Error("[frida] WeChatAppEx.exe process not found");
        }
        const wmpfProcess = processes.find(
            (process) => process.pid === wmpfPid,
        );
        // A restricted process snapshot may omit the browser process itself
        // while still listing its children with a valid ppid. In that case use
        // the children to extract the WMPF runtime path and attach by pid.
        const wmpfChildren = wmpfProcesses.filter(
            (process) => Number(process.parameters.ppid) === wmpfPid,
        );
        const hasFlueArg = (process: typeof wmpfProcesses[number] | undefined) => {
            const argv = process?.parameters.argv as Array<string> | undefined;
            return Array.isArray(argv) && argv.some((arg) => arg.startsWith("--flue-runtime-dir"));
        };
        const versionSource =
            (hasFlueArg(wmpfProcess) ? wmpfProcess : undefined) ??
            wmpfChildren.find((process) => hasFlueArg(process)) ??
            wmpfProcess ??
            wmpfChildren[0];
        if (versionSource === undefined) {
            throw new Error("[frida] wmpf browser process not found");
        }
        const wmpfProcessArgv = (versionSource.parameters.argv as Array<string> | undefined) ?? [];
        const flueRuntimeDir = wmpfProcessArgv.find(e => e.startsWith("--flue-runtime-dir"));
        // legacy wmpf path fall back
        const matchPath = flueRuntimeDir ? flueRuntimeDir : versionSource.parameters.path as string | undefined;
        const wmpfVersionMatch = matchPath
            ? matchPath.match(/\d+/g)
            : "";
        const wmpfVersion = wmpfVersionMatch
            ? Number(wmpfVersionMatch.pop())
            : 0;
        if (wmpfVersion === 0) {
            throw new Error("[frida] error in find wmpf version");
        }
        return { pid: Number(wmpfPid), version: wmpfVersion }
    }
}
