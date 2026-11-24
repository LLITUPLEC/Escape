"""Loopback-only capacity fixture. Uses disposable generated identities and a fresh PostgreSQL cluster."""
import argparse
from ctypes import (Structure, WinDLL, POINTER, byref, cast, c_void_p, c_uint32, c_uint64,
                    c_int64, c_size_t, c_int, c_wchar_p, get_last_error, WinError, sizeof)
from datetime import datetime, timezone
import hashlib
import json
import os
from pathlib import Path
import re
import subprocess
import sys
import threading
import time

import native_windows_stack as fixture

HERE = fixture.ROOT / ".cache/qa/shelter-capacity"
HERE.mkdir(parents=True, exist_ok=True)

HANDLE = c_void_p
DWORD = c_uint32
SIZE = c_size_t
U64 = c_uint64
PTR = c_void_p
GIB = 1024**3
LIB = WinDLL('kernel32', use_last_error=True)
PSAPI = WinDLL('psapi', use_last_error=True)

def bind(lib, name, result, *args):
    fn = getattr(lib, name)
    fn.argtypes, fn.restype = list(args), result
    return fn

def check(value):
    if not value:
        raise WinError(get_last_error())
    return value

class JobBasic(Structure):
    _fields_ = [('processTime',c_int64),('jobTime',c_int64),('flags',DWORD),
                ('minWS',SIZE),('maxWS',SIZE),('processCount',DWORD),('affinity',SIZE),
                ('priority',DWORD),('scheduling',DWORD)]

class Extended(Structure):
    _fields_ = [('basic',JobBasic),('io',U64 * 6),('processLimit',SIZE),('jobLimit',SIZE),
                ('processPeak',SIZE),('jobPeak',SIZE)]

class CpuRate(Structure):
    _fields_ = [('flags',DWORD),('rate',DWORD)]

class Counters(Structure):
    _fields_ = [('size',DWORD),('faults',DWORD),('peakWS',SIZE),('ws',SIZE),
                ('peakPaged',SIZE),('paged',SIZE),('peakNonPaged',SIZE),('nonPaged',SIZE),
                ('pagefile',SIZE),('peakPagefile',SIZE),('private',SIZE)]

class HostMemory(Structure):
    _fields_ = [('size',DWORD),('load',DWORD),('totalPhysical',U64),('freePhysical',U64),
                ('commitLimit',U64),('commitAvailable',U64),('virtual',U64),
                ('freeVirtual',U64),('unused',U64)]

class ThreadEntry(Structure):
    _fields_ = [('size',DWORD),('usage',DWORD),('thread',DWORD),('owner',DWORD),
                ('basePriority',c_int),('deltaPriority',c_int),('flags',DWORD)]

class JobAccounting(Structure):
    _fields_ = [('totalUser',c_int64),('totalKernel',c_int64),('periodUser',c_int64),
                ('periodKernel',c_int64),('faults',DWORD),('totalProcesses',DWORD),
                ('activeProcesses',DWORD),('terminated',DWORD),('io',U64 * 6)]

create_job = bind(LIB, 'CreateJobObjectW', HANDLE, PTR, c_wchar_p)
set_job = bind(LIB, 'SetInformationJobObject', c_int, HANDLE, c_int, PTR, DWORD)
get_job = bind(LIB, 'QueryInformationJobObject', c_int, HANDLE, c_int, PTR, DWORD, PTR)
assign_job = bind(LIB, 'AssignProcessToJobObject', c_int, HANDLE, HANDLE)
is_in_job = bind(LIB, 'IsProcessInJob', c_int, HANDLE, HANDLE, POINTER(c_int))
close_handle = bind(LIB, 'CloseHandle', c_int, HANDLE)
memory = bind(PSAPI, 'GetProcessMemoryInfo', c_int, HANDLE, PTR, DWORD)
get_times = bind(LIB, 'GetProcessTimes', c_int, HANDLE, PTR, PTR, PTR, PTR)
host_memory = bind(LIB, 'GlobalMemoryStatusEx', c_int, PTR)
logical_processors = bind(LIB, 'GetActiveProcessorCount', DWORD, c_uint32)
snapshot = bind(LIB, 'CreateToolhelp32Snapshot', HANDLE, DWORD, DWORD)
first_thread = bind(LIB, 'Thread32First', c_int, HANDLE, PTR)
next_thread = bind(LIB, 'Thread32Next', c_int, HANDLE, PTR)
open_thread = bind(LIB, 'OpenThread', HANDLE, DWORD, c_int, DWORD)
resume_thread = bind(LIB, 'ResumeThread', DWORD, HANDLE)
open_process = bind(LIB, 'OpenProcess', HANDLE, DWORD, c_int, DWORD)

def spawn_suspended(args, log, **kwargs):
    with log.open('ab') as stream:
        return subprocess.Popen(args, stdin=subprocess.DEVNULL, stdout=stream, stderr=subprocess.STDOUT,
                                creationflags=subprocess.CREATE_NO_WINDOW | 4, **kwargs)

def resume_only_thread(proc):
    enumeration = snapshot(4, 0)
    if enumeration == HANDLE(-1).value:
        raise WinError(get_last_error())
    try:
        entry = ThreadEntry()
        entry.size = sizeof(entry)
        check(first_thread(enumeration, byref(entry)))
        threads = []
        while True:
            if entry.owner == proc.pid:
                threads.append(entry.thread)
            if not next_thread(enumeration, byref(entry)):
                break
        assert len(threads)==1, threads
        thread = check(open_thread(2, False, threads[0]))
        try:
            assert resume_thread(thread) == 1
        finally:
            close_handle(thread)
    finally:
        close_handle(enumeration)

def postgres_job(memory_mib, cpu_cores):
    job = check(create_job(None, None))
    try:
        info = Extended()
        info.basic.flags, info.jobLimit = 0x200 | 0x2000, memory_mib * 1024**2
        check(set_job(job, 9, byref(info), sizeof(info)))
        count = logical_processors(0xffff)
        rate = CpuRate(5, round(10000 * cpu_cores / count))
        check(set_job(job, 15, byref(rate), sizeof(rate)))
        check(get_job(job, 9, byref(info), sizeof(info), None))
        check(get_job(job, 15, byref(rate), sizeof(rate), None))
        assert info.jobLimit==memory_mib*1024**2 and info.basic.flags & 0x200
        assert rate.rate==round(10000*cpu_cores/count) and rate.flags & 5 == 5
        return job, {'jobCommitLimitBytes':info.jobLimit, 'cpuRatePerTenThousand':rate.rate,
                     'requestedCpuCores':cpu_cores, 'requestedMemoryMiB':memory_mib,
                     'hardCpuCapCoreEquivalent':rate.rate*count/10000,
                     'sharedBuffersBytes':128*1024**2}
    except BaseException:
        close_handle(job)
        raise

def now():
    return datetime.now(timezone.utc).isoformat(timespec='milliseconds')

def write_json(path, report):
    path.write_text(json.dumps(report, indent=2) + '\n', encoding='utf-8')

class Budget:
    def __init__(self, process, out, pg_job, memory_mib, cpu_cores, pg_limits):
        self.process = process
        self.handle = HANDLE(int(process._handle))
        self.job = check(create_job(None, None))
        self.out = out
        self.event = threading.Event()
        self.thread = None
        self.error = None
        self.memory_limit = memory_mib * 1024**2
        self.cpu_limit = cpu_cores
        self.pg_limits = pg_limits
        self.low_since = None
        self.safety_stop = None
        self.peak = self.ticks = 0
        self.unexpected_exit = None
        self.last_time = self.last_cpu = None
        self.pg_job = pg_job
        self.last_pg_cpu = None
        try:
            self.enforce()
            self.stream = (out/'nakama-samples.jsonl').open('x', encoding='ascii', buffering=1)
            self.record()
            self.thread = threading.Thread(target=self.monitor, name='nakama counters', daemon=True)
            self.thread.start()
        except BaseException:
            close_handle(self.job)
            raise

    def enforce(self):
        info = Extended()
        # PROCESS_MEMORY (hard private commit) and KILL_ON_JOB_CLOSE.
        info.basic.flags, info.processLimit = 0x100 | 0x2000, self.memory_limit
        check(set_job(self.job, 9, byref(info), sizeof(info)))
        self.host_cores = logical_processors(0xffff)
        assert 1 <= self.host_cores <= 64
        # CPU rate uses units of 1/100 of one percent of all logical processors.
        self.rate = round(10000 * self.cpu_limit / self.host_cores)
        rate = CpuRate(1 | 4, self.rate)
        check(set_job(self.job, 15, byref(rate), sizeof(rate)))
        check(assign_job(self.job, self.handle))
        membership = c_int()
        check(is_in_job(self.handle, self.job, byref(membership)))
        assert membership.value == 1
        check(get_job(self.job, 9, byref(info), sizeof(info), None))
        check(get_job(self.job, 15, byref(rate), sizeof(rate), None))
        assert info.processLimit == self.memory_limit and info.basic.flags & 0x100
        assert rate.rate == self.rate and rate.flags & 5 == 5
        self.limits = {'verifiedUtc':now(),'pid':self.process.pid,'assignedToVerifiedJob':True,
                       'privateCommitLimitBytes':info.processLimit,'hostLogicalProcessors':self.host_cores,
                       'requestedCpuCores':self.cpu_limit,'requestedMemoryMiB':self.memory_limit//1024**2,
                       'cpuRatePerTenThousand':rate.rate,'hardCpuCapCoreEquivalent':rate.rate*self.host_cores/10000,
                       'cpuCapFlags':rate.flags,'windowsJobFlags':info.basic.flags,
                       'hostMemoryGuard':({'availablePhysicalBelowMiB':250,'continuousSeconds':30}
                                          if self.memory_limit>GIB else None)}
        write_json(self.out/'nakama-limits.json', self.limits)

    def record(self):
        rc = self.process.poll()
        if rc is not None:
            if not self.safety_stop:
                self.unexpected_exit = rc
            info = Extended()
            check(get_job(self.job, 9, byref(info), sizeof(info), None))
            self.peak = max(self.peak, info.processPeak)
            self.stream.write(json.dumps({'utc':now(),'pid':self.process.pid,'exitCode':rc,
                                          'unexpectedExitCode':self.unexpected_exit,'hostSafetyStop':self.safety_stop,
                                          'peakPrivateBytes':self.peak})+'\n')
            return False
        c = Counters()
        c.size = sizeof(c)
        check(memory(self.handle, byref(c), sizeof(c)))
        t = (U64 * 4)()
        check(get_times(self.handle, *[byref(t, n * sizeof(U64)) for n in range(4)]))
        h = HostMemory()
        h.size = sizeof(h)
        check(host_memory(byref(h)))
        info = Extended()
        check(get_job(self.job, 9, byref(info), sizeof(info), None))
        clock = time.monotonic()
        gap = clock-self.last_time if self.last_time is not None else 0
        cpu = (t[2] + t[3])/10**7
        cpu_one_core = (cpu - self.last_cpu) / gap if gap > 0 else None
        pg = JobAccounting()
        check(get_job(self.pg_job, 8, byref(pg), sizeof(pg), None))
        pg_seconds = (pg.totalUser + pg.totalKernel) / 10**7
        pg_cores = (pg_seconds - self.last_pg_cpu) / gap if gap > 0 else None
        pg_mem = Extended()
        check(get_job(self.pg_job, 9, byref(pg_mem), sizeof(pg_mem), None))
        self.last_pg_cpu = pg_seconds
        self.last_time, self.last_cpu = clock, cpu
        self.peak = max(self.peak, c.peakPagefile, info.processPeak)
        self.ticks += 1
        row = {'utc':now(),'monotonic':clock,'pid':self.process.pid,'privateBytes':c.private,
               'peakPrivateBytes':self.peak,'workingSetBytes':c.ws,'peakWorkingSetBytes':c.peakWS,
               'cpuSeconds':cpu,'cpuCoresInInterval':cpu_one_core,'freeHostPhysicalBytes':h.freePhysical,
               'freeHostCommitBytes':h.commitAvailable,'alive':True,
               'postgresJobCpuSeconds':pg_seconds,'postgresCpuCoresInInterval':pg_cores,
               'postgresJobPeakCommitBytes':pg_mem.jobPeak,'postgresActiveProcesses':pg.activeProcesses,
               'nakamaJobHardMemoryBytes':self.memory_limit,'nakamaJobHardCpuCores':self.limits['hardCpuCapCoreEquivalent'],
               'postgresJobHardMemoryBytes':self.pg_limits['jobCommitLimitBytes'],
               'postgresJobHardCpuCores':self.pg_limits['hardCpuCapCoreEquivalent']}
        self.stream.write(json.dumps(row,separators=(',',':'))+'\n')
        if self.memory_limit>GIB:
            if gap>6:
                self.low_since=None
            if h.freePhysical < 250*1024**2:
                if self.low_since is None:
                    self.low_since = clock
                elif clock - self.low_since >= 30 and not self.safety_stop:
                    self.safety_stop = {'utc':now(),'reason':'sustained_low_host_available_memory',
                                        'durationSeconds':clock-self.low_since,'availableBytes':h.freePhysical}
                    write_json(self.out/'host-safety-stop.json',self.safety_stop)
                    self.process.terminate()
            else:
                self.low_since = None
        return True

    def monitor(self):
        try:
            while not self.event.wait(2) and self.record():
                pass
        except BaseException as error:
            self.error = str(error)

    def finish(self):
        self.event.set()
        self.thread.join(5)
        try:
            if self.unexpected_exit is None:
                self.record()
            write_json(self.out/'nakama-summary.json', {'stoppedSamplingUtc':now(),'pid':self.process.pid,
                       'samples':self.ticks,'peakPrivateBytes':self.peak,'restartCount':0,
                       'privateCommitLimitBytes':self.memory_limit,'hostSafetyStop':self.safety_stop,
                       'unexpectedExitCode':self.unexpected_exit,'samplingError':self.error})
        finally:
            self.stream.close()
        assert self.error is None, self.error

def validate_runtime(root):
    # The fixture copies the candidate Lua files, then generates its catalogue seed.
    runtime = root / "runtime"
    source = {p.name: p for p in (fixture.NAKAMA / "modules").glob("*.lua")}
    installed = {p.name: p for p in runtime.glob("*.lua")}
    assert installed.keys() == source.keys() | {"zz_escape_seed.lua"}
    hashes = {name: hashlib.sha256(p.read_bytes()).hexdigest() for name, p in installed.items()}
    for name, file in source.items():
        assert file.read_bytes() == installed[name].read_bytes(), name
    return {"files": len(hashes), "source": "local working copy", "sha256": hashes}

def main():
    own = argparse.ArgumentParser(description=__doc__, add_help=False)
    own.add_argument('--run-label', default=None)
    own.add_argument('--nakama-memory-mib', type=int, choices=[1024,2048,5120], default=1024,
                     help='Hard Windows Job process private commit cap in MiB')
    own.add_argument('--nakama-cpu', type=float, choices=[.75,1.75,2.,2.25], default=.75)
    own.add_argument('--postgres-cpu', type=float, choices=[.5,1.,1.25,1.5,1.75], default=.5)
    own.add_argument('--postgres-memory-mib', type=int, choices=[384,768,1024], default=384)
    own.add_argument('--gomaxprocs', type=int, choices=[2,3], default=None,
                     help='Emulate the Go 1.25 Linux scheduler for the production fractional quota')
    own.add_argument('--go-memory-mib', type=int, choices=[768,832,4096], default=None,
                     help='Optional separate test of a soft Go GC target within the selected hard cap')
    options, remaining = own.parse_known_args()
    if options.go_memory_mib and options.go_memory_mib >= options.nakama_memory_mib:
        own.error('The soft Go memory target must be below the hard Nakama limit')
    name = options.run_label or 'run-'+str(time.time_ns())
    assert Path(name).name==name and name not in {'.','..'}
    out = HERE/name
    out.mkdir()
    print('Fixture measurements: '+str(out), flush=True)
    original_config, original_start, original_stop = fixture.write_nakama_config, fixture.start, fixture.stop
    original_wait = fixture.wait_ready
    server_log = None
    def ready(process, condition, description):
        result=original_wait(process, condition, description)
        if description=='Nakama':
            with server_log.open('rb') as file:
                report=file.read(400000)
            match=re.search(rb'SCHED\s+\d+ms:\s+gomaxprocs=(\d+)',report)
            assert match,'Runtime failed to emit initial scheduler state'
            processors=int(match.group(1))
            if options.gomaxprocs:
                assert processors==options.gomaxprocs
            write_json(out/'go-runtime.json',{'goVersion':'1.25.5',
                       'observedSchedulerProcessors':processors,'requestedGomaxprocs':options.gomaxprocs,
                       'requestedGoMemoryLimitMiB':options.go_memory_mib,
                       'schedulerTraceIntervalMs':86400000})
        return result
    def configure(root, log, environment, console_mfa):
        cfg, settings, password = original_config(root, log, environment, console_mfa)
        (out / 'log-name.txt').write_text(log.name, encoding='ascii')
        evidence = validate_runtime(root)
        evidence['luaMin'] = settings['runtime']['lua_min_count']
        evidence['luaMax'] = settings['runtime']['lua_max_count']
        evidence['dbPoolOpen'] = settings['database']['max_open_conns']
        evidence['dbPoolIdle'] = settings['database']['max_idle_conns']
        evidence['maxMessageBytes'] = settings['socket']['max_message_size_bytes']
        evidence['adminDeliveryDisabled'] = True
        write_json(out/'fixture.json', evidence)
        return cfg, settings, password
    budgets = {}
    pg_jobs = []
    pg_limits = {}
    original_logged = fixture.run_logged
    def run_logged(args, log, **kwargs):
        if Path(args[0]).name.lower()!='pg_ctl.exe' or args[1]!='start':
            return original_logged(args, log, **kwargs)
        args=list(args)
        assert args[-1].endswith('shared_buffers=32MB')
        args[-1]=args[-1].replace('shared_buffers=32MB','shared_buffers=128MB')
        job, evidence = postgres_job(options.postgres_memory_mib, options.postgres_cpu)
        pg_jobs.append(job)
        pg_limits.update(evidence)
        launcher=spawn_suspended(args, log, **kwargs)
        try:
            check(assign_job(job, HANDLE(int(launcher._handle))))
            resume_only_thread(launcher)
            assert launcher.wait(timeout=90)==0, 'Local PostgreSQL startup failed'
            datadir=Path(args[args.index('-D')+1])
            lines=(datadir/'postmaster.pid').read_text('ascii').splitlines()
            assert Path(lines[1]).resolve()==datadir.resolve()
            master=check(open_process(0x1000,False,int(lines[0])))
            try:
                member=c_int()
                check(is_in_job(master,job,byref(member)))
                assert member.value==1
            finally:
                close_handle(master)
            evidence.update(verifiedPostmasterPid=int(lines[0]), inheritedJobMembership=True)
            write_json(out/'postgres-limits.json', evidence)
        finally:
            if launcher.poll() is None:
                original_stop(launcher)
    def launch(args, log, **kwargs):
        nonlocal server_log
        if Path(args[0]).name.lower() == 'nakama.exe':
            server_log=log
            env=dict(kwargs['env'])
            env['GODEBUG']='schedtrace=86400000'
            if options.gomaxprocs:
                env['GOMAXPROCS']=str(options.gomaxprocs)
            if options.go_memory_mib:
                env['GOMEMLIMIT']=str(options.go_memory_mib)+'MiB'
            kwargs['env']=env
            proc = spawn_suspended(args, log, **kwargs)
            try:
                assert len(pg_jobs)==1
                budgets[proc.pid] = Budget(proc, out, pg_jobs[0], options.nakama_memory_mib, options.nakama_cpu, pg_limits)
                resume_only_thread(proc)
            except BaseException:
                original_stop(proc)
                raise
            return proc
        return original_start(args, log, **kwargs)
    def stopping(proc):
        budget = budgets.pop(proc.pid, None)
        if budget is None:
            return original_stop(proc)
        try:
            budget.finish()
        finally:
            try:
                original_stop(proc)
            finally:
                close_handle(budget.job)
    fixture.write_nakama_config, fixture.start, fixture.stop = configure, launch, stopping
    fixture.wait_ready = ready
    fixture.run_logged = run_logged
    sys.argv = [sys.argv[0], *(str(out) if arg == '{measurements}' else arg for arg in remaining)]
    try:
        return fixture.main()
    finally:
        for job in pg_jobs:
            close_handle(job)

if __name__ == '__main__':
    raise SystemExit(main())
