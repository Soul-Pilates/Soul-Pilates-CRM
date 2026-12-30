"""Isolated Docker targets, no host credentials or temporary production dumps."""
import argparse
import base64
import datetime
import fcntl
import json
import os
from pathlib import Path
import re
import subprocess
import sys

HERE = Path(__file__).resolve().parent
BACKUPS = HERE.parents[1] / 'backups' / 'staging-catalog'


def inspect(name, service):
    info = json.loads(subprocess.check_output(['docker', 'inspect', name]))[0]
    if info['Name'] != '/' + name or info['Config']['Labels'].get('com.docker.compose.service') != service:
        raise ValueError('Unexpected container identity: ' + name)
    return info


def shell(container, code):
    # Use the inspected ID to prevent name reuse. Keep credentials inside the container.
    command = ['docker', 'exec', '-i', container['Id'], 'sh', '-ec',
               'exec mongosh --quiet --norc --host 127.0.0.1 --authenticationDatabase admin '
               '-u "$MONGO_INITDB_ROOT_USERNAME" -p "$MONGO_INITDB_ROOT_PASSWORD" soulpilates --file /dev/stdin']
    result = subprocess.run(command, input=code, text=True, stdout=subprocess.PIPE, check=True)
    return result.stdout.strip()


def sync(args):
    dest = inspect('soulpilates-staging-mongo', 'mongo')
    backend = inspect('soulpilates-staging-backend', 'backend')
    project = dest['Config']['Labels']['com.docker.compose.project']
    if backend['Config']['Labels']['com.docker.compose.project'] != project:
        raise ValueError('Staging services belong to different projects')
    mount, = [m['Source'] for m in dest['Mounts'] if m['Destination'] == '/data/db']
    if not mount.endswith('/data-staging/mongo'):
        raise ValueError('Unexpected staging data path')
    if (args.apply or args.rollback) and backend['State']['Status'] != 'exited':
        raise ValueError('Stop only soulpilates-staging-backend during apply/rollback')
    identity = [dest['Id'], backend['Id'], backend['State']['FinishedAt']]
    if args.rollback:
        if not re.fullmatch(r'\d{8}T\d{12}Z', args.rollback):
            raise ValueError('Invalid backup ID')
        record = json.loads((BACKUPS / (args.rollback + '.json')).read_text())
        if identity != record['target']:
            raise ValueError('Rollback refused: backend restarted or containers changed')
        data = record['plan']
    else:
        src = inspect('soulpilates-prod-mongo', 'mongo')
        source, = [m['Source'] for m in src['Mounts'] if m['Destination'] == '/data/db']
        if (not source.endswith('/data/mongo') or source == mount or src['Id'] == dest['Id']
                or project == src['Config']['Labels']['com.docker.compose.project']):
            raise ValueError('Source and destination must be distinct Compose stacks')
        options = json.dumps(dict(days=args.days, settings=args.include_settings))
        data = shell(src, 'const options=' + options + ';\n' + (HERE / 'export.js').read_text())

    def stage(mode, payload):
        encoded = base64.b64encode(payload.encode()).decode()
        return shell(dest, f'const mode="{mode}", input=EJSON.parse(Buffer.from("{encoded}", "base64").toString());\n'
                     + (HERE / 'stage.js').read_text())

    if args.rollback:
        print(stage('rollback', data))
        return
    plan = stage('plan', data)
    parsed = json.loads(plan)
    def readable(obj):
        if len(obj) == 1 and next(iter(obj)) in ('$numberInt', '$numberLong', '$numberDecimal'):
            return next(iter(obj.values()))
        return obj
    print(json.dumps(json.loads(plan, object_hook=readable)['summary'], indent=2))
    if not args.apply:
        print('Dry run. No data written.')
        return
    if not any(parsed['add'].values()) and not parsed['settings']:
        print('No changes.')
        return
    stamp = datetime.datetime.now(datetime.timezone.utc).strftime('%Y%m%dT%H%M%S%fZ')
    with (BACKUPS / (stamp + '.json')).open('x') as out:
        json.dump(dict(target=identity, plan=plan), out)
        out.flush()
        os.fsync(out.fileno())
    print('Undo backup saved. Rollback before restarting backend: --rollback ' + stamp, flush=True)
    print(stage('apply', plan))


if __name__ == '__main__':
    parser = argparse.ArgumentParser(description=__doc__)
    mode = parser.add_mutually_exclusive_group()
    mode.add_argument('--dry-run', action='store_true')
    mode.add_argument('--apply', action='store_true')
    mode.add_argument('--rollback', metavar='BACKUP_ID')
    parser.add_argument('--days', type=int, default=30)
    parser.add_argument('--include-settings', action='store_true')
    args = parser.parse_args()
    if not 1 <= args.days <= 90 or (args.rollback and (args.days != 30 or args.include_settings)):
        parser.error('Use 1–90 days. Rollback takes only the backup ID.')
    os.umask(0o077)
    try:
        # Lock the script inode, so even a preview needs no writable directory.
        with HERE.joinpath('sync.py').open() as lock:
            fcntl.flock(lock, fcntl.LOCK_EX | fcntl.LOCK_NB)
            if args.apply:
                BACKUPS.mkdir(parents=True, exist_ok=True)
            sync(args)
    except subprocess.CalledProcessError:
        sys.exit('Docker/MongoDB operation failed. Check the previous message before restarting staging.')
    except (OSError, ValueError, KeyError, TypeError) as err:
        sys.exit(str(err))
