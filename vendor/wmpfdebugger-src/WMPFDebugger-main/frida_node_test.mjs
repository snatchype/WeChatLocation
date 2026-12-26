import * as frida from "frida";
const localDevice = await frida.getLocalDevice();
console.log("frida", frida.version ?? Object.keys(frida).slice(0,20));
console.log("Scope", frida.Scope);
for (const scope of [frida.Scope?.Metadata ?? "metadata"]) {
  const processes = await localDevice.enumerateProcesses({ scope });
  console.log("count", processes.length, "scope", scope);
  for (const p of processes) {
    if (p.name.toLowerCase().includes("wechat") || p.name.toLowerCase().includes("weixin")) {
      console.log(p.pid, p.name, "ppid", p.parameters?.ppid, "argv0", p.parameters?.argv?.[0]);
    }
  }
  const wmpfProcesses = processes.filter(p => p.name === "WeChatAppEx.exe");
  console.log("wmpf count", wmpfProcesses.length);
  const wmpfPids = wmpfProcesses.map(p => p.parameters.ppid !== undefined ? Number(p.parameters.ppid) : 0);
  console.log("wmpfPids", wmpfPids);
  const wmpfPid = wmpfPids.sort((a,b) => wmpfPids.filter(v=>v===a).length - wmpfPids.filter(v=>v===b).length).pop();
  console.log("selected", wmpfPid);
  console.log("found", processes.find(p => p.pid === wmpfPid));
}
