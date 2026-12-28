/**
 * migrate-muscle-areas.js
 * ─────────────────────────────────────────────────────────────────
 * One-time MongoDB migration: converts old uppercase zone names
 * (e.g. "CORE", "GLUTES") stored in ClassBlueprints.MuscleAreas
 * to the MuscleMapJS SDK Muscle IDs (e.g. "abs", "gluteal").
 *
 * Run via mongosh:
 *   mongosh mongodb://localhost:27017/SoulPilates Tools/Archive/data-fixes/migrate-muscle-areas.js
 * Or against Atlas:
 *   mongosh "mongodb+srv://..." Tools/Archive/data-fixes/migrate-muscle-areas.js
 * ─────────────────────────────────────────────────────────────────
 */

const MAPPING = {
  // Old zone          → MuscleMapJS IDs
  'NECK':             ['neck'],
  'SHOULDERS':        ['deltoids'],
  'CHEST':            ['chest'],
  'CORE':             ['abs'],
  'ABS':              ['abs'],
  'UPPER_ABS':        ['upper-abs'],
  'LOWER_ABS':        ['lower-abs'],
  'ARMS':             ['biceps', 'triceps'],
  'BICEPS':           ['biceps'],
  'TRICEPS':          ['triceps'],
  'FOREARM':          ['forearm'],
  'HIP_FLEXORS':      ['hip-flexors'],
  'LEGS':             ['quadriceps', 'hamstring'],
  'QUADS':            ['quadriceps'],
  'HAMSTRINGS':       ['hamstring'],
  'CALVES':           ['calves'],
  'GLUTES':           ['gluteal'],
  'BACK':             ['upper-back', 'lower-back'],
  'UPPER_BACK':       ['upper-back'],
  'LOWER_BACK':       ['lower-back'],
  'OBLIQUES':         ['obliques'],
  'TRAPEZIUS':        ['trapezius'],
  'FULL_BODY':        ['abs','chest','quadriceps','gluteal','upper-back','lower-back','deltoids','hamstring'],
  // pass-through: already a valid SDK ID (lowercase, hyphenated)
};

function mapArea(area) {
  const upper = (area || '').toUpperCase().replace(/[\s-]/g, '_');
  if (MAPPING[upper]) return MAPPING[upper];
  // Attempt lowercase passthrough as-is (already migrated or SDK ID)
  const lower = (area || '').toLowerCase();
  return [lower];
}

const col = db.getCollection('ClassBlueprints');
let total = 0, changed = 0, skipped = 0;

col.find({ MuscleAreas: { $exists: true, $ne: [] } }).forEach((doc) => {
  total++;
  const original = doc.MuscleAreas ?? [];
  const newAreas = [...new Set(original.flatMap(mapArea).filter(Boolean))];

  // Check if anything changed
  const same =
    newAreas.length === original.length &&
    newAreas.every((v, i) => v === original[i]);

  if (same) {
    skipped++;
    return;
  }

  col.updateOne(
    { _id: doc._id },
    {
      $set:   { MuscleAreas: newAreas },
      $unset: { MuscleImageUrl: '' }   // remove deprecated field
    }
  );
  changed++;
  print(`  [changed] ${doc.ClassName ?? doc._id}: ${JSON.stringify(original)} → ${JSON.stringify(newAreas)}`);
});

print(`\n✅ Migration complete. Total: ${total}, Changed: ${changed}, Already current: ${skipped}`);
