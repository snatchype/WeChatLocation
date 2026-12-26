export interface WmpfProcessInfo {
    pid: number;
    version: number;
}

export interface IPlatform {
    findWmpfProcess(): Promise<WmpfProcessInfo>;
    /** All running WMPF browser processes, when the platform can list them. */
    findWmpfProcesses?(): Promise<WmpfProcessInfo[]>;
}
