// Production side. Project at the server; never transfer raw customer/staff documents.
const project = fields => Object.fromEntries(fields.split(' ').map(k => [k, 1]));
const read = (name, query, fields) =>
  db.getCollection(name).find(query, project(fields)).limit(5001).maxTimeMS(15000).toArray();
const start = new Date();
const end = new Date(+start + options.days * 86400000);
const publicClasses = {IsFreelance: {$ne:true}, Format: {$in:['GROUP','MAT','DUO','PRIVATE']}};
const data = {
  ClassBlueprints: read('ClassBlueprints', {...publicClasses, IsActive:true, DefaultIsPublic:{$ne:false}},
    'ClassName Format FocusArea DifficultyLevel DurationMinutes DefaultCapacity DropInPrice TaxRate EquipmentType EquipmentTypes DefaultInstructorId IsActive'),
  CalendarSessions: read('CalendarSessions', {...publicClasses, Status:'SCHEDULED', IsPublic:{$ne:false},
    Origin:{$nin:['BLOCK','FREELANCE']}, StartTime:{$gt:start,$lt:end}, Capacity:{$gt:0}},
    'ClassBlueprintId InstructorId StartTime EndTime Capacity Format Status DropInPrice EquipmentType EquipmentTypes'),
  Products: read('Products', {IsActive:true, Type:'PACKAGE', HiddenFromOnline:{$ne:true}},
    'Name Type FormatRestriction BasePrice TaxRate Credits ValidityDays MaxFreezeDays IsActive IsFeatured DisplayOrder'),
  Settings: options.settings ? read('Settings', {}, 'DepositPercentage ReservationExpiryMinutes') : []
};
if (Object.values(data).some(rows => rows.length > 5000)) throw Error('Catalog too large. Narrow the window.');
if (options.settings && data.Settings.length !== 1) throw Error('Expected one production settings document');
print(EJSON.stringify(data, {relaxed:false}));
