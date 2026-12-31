#!/usr/bin/env bash
# Disposable local MongoDB pair. No production or staging container names in the test copy.
set -euo pipefail
cd "$(dirname "$0")/../.."
tmp=$(mktemp -d)
prefix=spcatalog-$$
prod=$prefix-prod-mongo
stg=$prefix-staging-mongo
api=$prefix-staging-backend
cleanup() {
  docker rm -fv "$prod" "$stg" "$api" >/dev/null 2>&1 || true
  rm -rf "$tmp"
}
trap cleanup EXIT
mkdir -p "$tmp/scripts/catalog"
cp scripts/sync-staging-catalog.sh "$tmp/scripts/"
cp scripts/catalog/*.js "$tmp/scripts/catalog/"
sed "s/soulpilates-/$prefix-/g" scripts/catalog/sync.py > "$tmp/scripts/catalog/sync.py"
cd "$tmp"
run() { scripts/sync-staging-catalog.sh "$@"; }
query() {
  docker exec "$1" mongosh --quiet -u test -p catalog-test --authenticationDatabase admin soulpilates --eval "$2"
}
for env in prod staging; do
  dir=data
  if [[ $env == staging ]]; then dir=data-staging; fi
  mkdir -p "$tmp/$dir/mongo"
  docker run --network none --name "$prefix-$env-mongo" -d \
    --label com.docker.compose.project="$prefix-$env" --label com.docker.compose.service=mongo \
    -v "$tmp/$dir/mongo:/data/db" -e MONGO_INITDB_ROOT_USERNAME=test \
    -e MONGO_INITDB_ROOT_PASSWORD=catalog-test mongo:7.0 >/dev/null
done
docker run --network none --name "$api" --label com.docker.compose.project="$prefix-staging" \
  --label com.docker.compose.service=backend mongo:7.0 true
for db in "$prod" "$stg"; do
  for i in {1..40}; do
    if query "$db" 'db.runCommand({ping:1})' >/dev/null 2>&1; then break; fi
    sleep 1
  done
done
query "$prod" '
const t=ObjectId(), b=ObjectId();
db.Staff.insertOne({_id:t,Name:"PRIVATE",Email:"PRIVATE"});
db.ClassBlueprints.insertOne({_id:b,ClassName:"Test",Format:"GROUP",IsActive:true,DefaultInstructorId:t,DropInPrice:Decimal128("10000"),Notes:"PRIVATE"});
const s={ClassBlueprintId:b,InstructorId:t,InstructorName:"PRIVATE",Capacity:8,CurrentBookings:4,Status:"SCHEDULED",Format:"GROUP",StartTime:new Date(Date.now()+86400000),EndTime:new Date(Date.now()+90000000)};
db.CalendarSessions.insertMany([s,{...s,IsPublic:false},{...s,IsFreelance:true},{...s,StartTime:new Date(0)}]);
db.Products.insertOne({Name:"Demo",Type:"PACKAGE",IsActive:true,BasePrice:Decimal128("10000")});
db.Settings.insertOne({DepositPercentage:30,ReservationExpiryMinutes:10,StripeKey:"PRIVATE"});
db.SePaySettings.insertOne({Secret:"PRIVATE"}); db.PayOsSettings.insertOne({secret:"PRIVATE"})' >/dev/null
query "$stg" '
db.Settings.insertOne({DepositPercentage:20,AllowOnlinePayment:false});
db.SePaySettings.insertOne({Secret:"preserve"}); db.PayOsSettings.insertOne({secret:"preserve"});
db.CalendarSessions.insertOne({CurrentBookings:3})' >/dev/null
run --dry-run
query "$stg" 'assert.equal(0,db.Products.countDocuments({}))'
run --apply
query "$stg" 'assert.equal(20,db.Settings.findOne().DepositPercentage)'
run --days 7 --include-settings --apply
run --include-settings --apply | grep 'No changes'
query "$stg" '
assert.equal(2,db.CalendarSessions.countDocuments({}));
const s=db.CalendarSessions.findOne({Status:"SCHEDULED"});
assert.equal(0,s.CurrentBookings);
assert(db.Staff.findOne({_id:s.InstructorId}));
assert(db.ClassBlueprints.findOne({_id:s.ClassBlueprintId}));
assert.equal(30,db.Settings.findOne().DepositPercentage);
assert.equal(false,db.Settings.findOne().AllowOnlinePayment);
assert.equal("preserve",db.SePaySettings.findOne().Secret);
assert.equal("preserve",db.PayOsSettings.findOne().secret);
assert.equal("decimal",db.Products.aggregate([{$project:{type:{$type:"$BasePrice"}}}]).next().type)'
if grep -q PRIVATE backups/staging-catalog/*.json; then exit 1; fi
files=(backups/staging-catalog/*.json)
first=$(basename "${files[0]}" .json)
query "$stg" 'db.Products.updateOne({},{$set:{Name:"Edited"}})' >/dev/null
if run --rollback "$first" >error.log 2>&1; then exit 1; fi
grep 'Changed staging record' error.log
query "$stg" 'db.Products.updateOne({},{$set:{Name:"Demo"}})' >/dev/null
for file in "${files[1]}" "${files[0]}"; do
  id=$(basename "$file" .json)
  run --rollback "$id"
done
query "$stg" 'assert.equal(1,db.CalendarSessions.countDocuments({}));assert.equal(3,db.CalendarSessions.findOne().CurrentBookings);assert.equal(20,db.Settings.findOne().DepositPercentage);assert.equal(0,db.Staff.countDocuments({}))'
query "$prod" 'assert.equal(4,db.CalendarSessions.countDocuments({}))'
docker start -a "$api"
if run --rollback "$first" >error.log 2>&1; then exit 1; fi
grep 'backend restarted' error.log
echo 'Catalog integration passed.'
