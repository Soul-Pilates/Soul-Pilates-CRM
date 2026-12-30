// Only ever executed in staging. No collection names or operators from the source.
const collections = ['Staff','ClassBlueprints','Products','CalendarSessions'];
const fields = ['DepositPercentage','ReservationExpiryMinutes'];
const encode = value => EJSON.stringify(value, {relaxed:false});
const same = (a,b) => encode(a) === encode(b);
const has = (o,k) => Object.prototype.hasOwnProperty.call(o,k);
const pick = obj => Object.fromEntries(fields.filter(k => has(obj,k)).map(k => [k,obj[k]]));
const hash = require('crypto');
function mapped(name, id) {
  if (!id || !/^[a-f0-9]{24}$/.test(String(id))) throw Error('Expected ObjectId');
  return ObjectId(hash.createHash('sha256').update('staging-catalog-v1:'+name+':'+id).digest('hex').slice(0,24));
}

function plan() {
  const add = {}, summary = {};
  for (const name of collections) {
    add[name] = [];
    summary[name] = {insert:0, existing:0, skipped:0};
  }
  function include(name, row) {
    if (db.getCollection(name).findOne({_id:row._id}, {_id:1})) {
      summary[name].existing++;
      return;
    }
    add[name].push(row);
    summary[name].insert++;
  }
  const staff = new Map(), classes = new Map();
  function teacher(id) {
    if (!id) return null;
    const key = String(id);
    if (!staff.has(key)) {
      const _id = mapped('Staff', id);
      const row = {_id, Name:'HLV Test '+String(_id).slice(-8), Role:'INSTRUCTOR', IsActive:true};
      include('Staff', row);
      staff.set(key, row);
    }
    return staff.get(key);
  }
  for (const b of input.ClassBlueprints) {
    const t = teacher(b.DefaultInstructorId);
    const row = {...b, _id:mapped('ClassBlueprints', b._id), DefaultInstructorId:t?._id ?? null,
      DefaultInstructorName:t?.Name ?? null, WeeklySlots:[]};
    include('ClassBlueprints', row);
    classes.set(String(b._id), row);
  }
  for (const p of input.Products) include('Products', {...p, _id:mapped('Products', p._id)});
  for (const s of input.CalendarSessions) {
    const b = classes.get(String(s.ClassBlueprintId));
    if (!b || !s.InstructorId || !(s.EndTime > s.StartTime) || s.StartTime <= new Date()) {
      summary.CalendarSessions.skipped++;
      continue;
    }
    const t = teacher(s.InstructorId);
    include('CalendarSessions', {...s, _id:mapped('CalendarSessions',s._id),
      InstructorId:t._id, InstructorName:t.Name, ClassBlueprintId:b._id,
      ClassName:b.ClassName, DifficultyLevel:b.DifficultyLevel, FocusArea:b.FocusArea,
      IsPublic:true, CurrentBookings:0, Origin:'MANUAL'});
  }
  let settings = null;
  if (input.Settings.length) {
    const rows = db.Settings.find({}, {_id:1,DepositPercentage:1,ReservationExpiryMinutes:1}).limit(2).toArray();
    if (rows.length !== 1) throw Error('Initialize one staging Settings document first');
    const before = pick(rows[0]), after = pick(input.Settings[0]);
    for (const [key,limit] of [['DepositPercentage',100],['ReservationExpiryMinutes',1440]]) {
      const n = Number(after[key]);
      if (!Number.isInteger(n) || n < 1 || n > limit) throw Error('Missing or invalid '+key);
    }
    if (!same(before,after)) settings = {_id:rows[0]._id,before,after};
    summary.settings = settings ? {before,after} : 'unchanged';
  }
  return {add,settings,summary};
}

function execute(undo) {
  const names = undo ? [...collections].reverse() : collections;
  const settings = input.settings;
  // Check the entire delta before deleting anything. Refuse rollback on drift.
  if (undo) {
    for (const name of names) {
      for (const row of input.add[name]) {
        if (!(row._id instanceof ObjectId)) throw Error('Invalid rollback ID');
        const live = db.getCollection(name).findOne({_id:row._id});
        if (live && !same(live,row)) throw Error('Changed staging record in '+name+'; refusing rollback');
      }
    }
  }
  if (settings) {
    const {_id,before,after} = settings;
    if (!(_id instanceof ObjectId) || !same(before,pick(before)) || !same(after,pick(after)))
      throw Error('Invalid settings journal');
    const current = db.Settings.findOne({_id}, {DepositPercentage:1,ReservationExpiryMinutes:1});
    if (!current || !(same(pick(current),before) || (undo && same(pick(current),after))))
      throw Error('Staging settings changed');
    const target = undo ? before : after;
    const unset = Object.fromEntries(fields.filter(k => !has(target,k)).map(k => [k,'']));
    if (!same(pick(current),target)) {
      const result = db.Settings.updateOne({_id}, {$set:target,$unset:unset});
      if (result.matchedCount !== 1) throw Error('Missing settings');
    }
  }
  for (const name of names) {
    const c = db.getCollection(name);
    if (undo) {
      for (const row of input.add[name]) c.deleteOne({_id:row._id});
    } else if (input.add[name].length) {
      c.insertMany(input.add[name], {ordered:true});
    }
  }
  print(undo ? 'Rollback complete.' : 'Catalog imported.');
}
if (mode === 'plan') print(encode(plan()));
else if (mode === 'apply' || mode === 'rollback') execute(mode === 'rollback');
else throw Error('Invalid operation');
