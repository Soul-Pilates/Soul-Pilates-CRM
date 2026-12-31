// Soul Pilates CRM demo seed for MongoDB.
// Run inside mongosh against the "soulpilates" database.

const dbName = "soulpilates";
const target = db.getSiblingDB(dbName);

function oid() { return new ObjectId(); }
function iso(value) { return ISODate(value); }
function dec(value) { return NumberDecimal(String(value)); }
function daysFrom(date, days) {
  const d = new Date(date);
  d.setUTCDate(d.getUTCDate() + days);
  return d;
}

print(`Refreshing database: ${dbName}`);
target.dropDatabase();

const now = iso("2026-06-30T03:00:00Z");

const modules = [
  ["dashboard", "Dashboard", "/admin"],
  ["calendar", "Schedule", "/admin/calendar"],
  ["classes", "Classes", "/admin/classes"],
  ["clients", "Clients", "/admin/clients"],
  ["products", "Products", "/admin/products"],
  ["studio-rentals", "Studio Rentals", "/admin/studio-rentals"],
  ["class-blueprints", "Class Blueprints", "/admin/class-blueprints"],
  ["pos", "Point of Sale", "/admin/pos"],
  ["invoices", "Invoices", "/admin/invoices"],
  ["bookings", "Bookings", "/admin/bookings"],
  ["expenses", "Expenses & P&L", "/admin/expenses"],
  ["washout", "Washout", "/admin/washout"],
  ["analytics", "Analytics", "/admin/analytics"],
  ["kpi-bonus", "KPI Bonus", "/admin/kpi-bonus"],
  ["staff", "Staff", "/admin/staff"],
  ["partners", "Partners", "/admin/partners"],
  ["promotions", "Promotions", "/admin/promotions"],
  ["owners", "Owners", "/admin/owners"],
  ["loans", "Owner Loans", "/admin/loans"],
  ["audit-log", "Audit Log", "/admin/audit-log"],
  ["settings", "Settings", "/admin/settings"],
].map(([Key, Label, Path]) => ({ Key, Label, Path }));

const roleAccess = [
  { RoleKey: "admin", IsEnabled: true, EnabledModuleKeys: modules.map(m => m.Key) },
  { RoleKey: "superadmin", IsEnabled: true, EnabledModuleKeys: modules.map(m => m.Key) },
  { RoleKey: "owner", IsEnabled: true, EnabledModuleKeys: modules.map(m => m.Key).filter(k => !["audit-log"].includes(k)) },
  { RoleKey: "manager", IsEnabled: true, EnabledModuleKeys: ["dashboard", "calendar", "classes", "clients", "products", "studio-rentals", "pos", "bookings", "analytics", "staff", "settings"] },
  { RoleKey: "receptionist", IsEnabled: true, EnabledModuleKeys: ["dashboard", "calendar", "classes", "clients", "products", "studio-rentals", "pos", "invoices", "bookings", "kpi-bonus"] },
  { RoleKey: "accountant", IsEnabled: true, EnabledModuleKeys: ["dashboard", "calendar", "classes", "bookings", "invoices", "expenses", "washout", "analytics", "staff"] },
];

const dailyTasks = [
  { _id: "water-plants", Name: "Water plants", IsActive: true },
  { _id: "clean-machines", Name: "Clean reformer machines", IsActive: true },
  { _id: "sweep-floors", Name: "Sweep and mop floors", IsActive: true },
  { _id: "post-story", Name: "Post Instagram story", IsActive: true },
  { _id: "post-reel", Name: "Post Instagram reel", IsActive: true },
  { _id: "reply-dms", Name: "Reply to DMs and messages", IsActive: true },
  { _id: "organize-desk", Name: "Organize reception desk", IsActive: true },
];

const settingsDoc = {
  _id: oid(),
  CreatedAt: now,
  UpdatedAt: now,
  MarketingSplitPercentage: dec(8),
  SavingsSplitPercentage: dec(22),
  OwnersSplitPercentage: dec(70),
  CancelWindowHoursGroup: 12,
  CancelWindowHoursPrivate: 24,
  CancelWindowHoursCreditGroup: 3,
  CancelWindowHoursCreditPrivate: 3,
  CancelWindowHoursOnlineGroup: 3,
  CancelWindowHoursOnlinePrivate: 3,
  CancelWindowHoursStudioGroup: 3,
  CancelWindowHoursStudioPrivate: 3,
  ExpenseCategories: [
    "Rent", "Utilities", "Staff Salaries", "Marketing & Advertising",
    "Cleaning & Maintenance", "Software Subscriptions", "Supplies",
    "Payment Processing Fees", "Equipment Purchase", "Other",
  ],
  StripeRoutingMode: "COMPANY_ACCOUNT",
  AllowOnlinePayment: false,
  AllowPartialPayment: false,
  AllowPayAtStudio: true,
  DepositPercentage: 30,
  StudioRentalGroupPerHeadFee: dec(250000),
  StudioRentalPrivatePerHeadFee: dec(450000),
  StudioRentalGroupPackagePrice: dec(7500000),
  StudioRentalGroupPackageCredits: 50,
  StudioRentalPrivatePackagePrice: dec(6000000),
  StudioRentalPrivatePackageCredits: 20,
  EnableReceptionistKpiProgram: true,
  ReceptionistKpiBonusPoolAmount: dec(5000000),
  ReceptionistDailyTaskCompletionPercent: dec(1),
  ReceptionistAttendanceCommissionPerHead: dec(10000),
  ReceptionistAttendanceSplitMode: "EQUAL_ACTIVE",
  ReceptionistDailyTasks: dailyTasks,
  ReceptionistRevenueTiers: [
    { _id: "rev-100", Label: "Tier 1", Goal: dec(100000000), RewardPercent: dec(10) },
    { _id: "rev-150", Label: "Tier 2", Goal: dec(150000000), RewardPercent: dec(10) },
    { _id: "rev-200", Label: "Tier 3", Goal: dec(200000000), RewardPercent: dec(10) },
  ],
  ReceptionistPackageSalesTiers: [
    { _id: "pkg-10", Label: "Tier 1", Goal: dec(10), RewardPercent: dec(10) },
    { _id: "pkg-15", Label: "Tier 2", Goal: dec(15), RewardPercent: dec(10) },
    { _id: "pkg-20", Label: "Tier 3", Goal: dec(20), RewardPercent: dec(10) },
  ],
  ReceptionistGoogleReviewTiers: [
    { _id: "revw-20", Label: "Tier 1", Goal: dec(20), RewardPercent: dec(5) },
    { _id: "revw-30", Label: "Tier 2", Goal: dec(30), RewardPercent: dec(5) },
    { _id: "revw-40", Label: "Tier 3", Goal: dec(40), RewardPercent: dec(5) },
  ],
  RoleAccessSettings: roleAccess,
  EnableWaitlistSystem: true,
  EnableReservationSystem: true,
  ReservationExpiryMinutes: 15,
  ReservationCleanupIntervalMinutes: 2,
  AllowGuestCheckout: false,
  CompanySchedule: {
    WeeklyHours: {
      "1": { Open: "08:00", Close: "20:00", Windows: [{ Open: "08:00", Close: "12:00" }, { Open: "13:00", Close: "20:00" }] },
      "2": { Open: "08:00", Close: "20:00", Windows: [{ Open: "08:00", Close: "12:00" }, { Open: "13:00", Close: "20:00" }] },
      "3": { Open: "08:00", Close: "20:00", Windows: [{ Open: "08:00", Close: "12:00" }, { Open: "13:00", Close: "20:00" }] },
      "4": { Open: "08:00", Close: "20:00", Windows: [{ Open: "08:00", Close: "12:00" }, { Open: "13:00", Close: "20:00" }] },
      "5": { Open: "08:00", Close: "20:00", Windows: [{ Open: "08:00", Close: "12:00" }, { Open: "13:00", Close: "20:00" }] },
      "6": { Open: "08:00", Close: "18:00", Windows: [{ Open: "08:00", Close: "12:00" }, { Open: "13:00", Close: "18:00" }] },
    },
    Holidays: [{ Date: "2026-07-20", Label: "Studio maintenance day" }],
    DateOverrides: [],
  },
  MaterialisationHorizonDays: 45,
};
target.Settings.insertOne(settingsDoc);
target.GlobalSettings.insertOne({ ...settingsDoc, _id: oid() });
target.RoleModuleDefinitions.insertMany(modules);

const staff = {
  santino: oid(), tuan: oid(), nhi: oid(), linna: oid(), emma: oid(),
  sarah: oid(), mai: oid(), linh: oid(), maya: oid(), james: oid(),
};
const rentalClients = { linh: oid(), maya: oid(), james: oid() };

target.Staff.insertMany([
  {
    _id: staff.santino, CreatedAt: iso("2025-11-01T00:00:00Z"), Name: "Santino",
    Role: "OWNER", Email: "santino@soulpilates.test", Phone: "+84 90 100 1001",
    CommissionModel: "FIXED_SALARY", BaseSalary: dec(5000000), IsActive: true,
  },
  {
    _id: staff.tuan, CreatedAt: iso("2025-11-01T00:00:00Z"), Name: "Tuan",
    Role: "OWNER", Email: "tuan@soulpilates.test", Phone: "+84 90 100 1002",
    CommissionModel: "FIXED_SALARY", BaseSalary: dec(0), IsActive: true,
  },
  {
    _id: staff.nhi, CreatedAt: iso("2025-12-01T00:00:00Z"), Name: "Nhi",
    Role: "INSTRUCTOR", Email: "nhi@soulpilates.test", Phone: "+84 90 100 1003",
    CommissionModel: "PERCENTAGE_TIERED", BaseSalary: dec(5000000), GroupFlatRatePerClass: dec(40000),
    GroupRatePerHead: dec(10000), FlatPrivateCommissionPct: dec("0.25"), HasTieredPrivateCommission: true,
    Tiers: [
      { MinClasses: 0, MaxClasses: 70, CommissionPercentage: dec("0.20") },
      { MinClasses: 71, MaxClasses: 120, CommissionPercentage: dec("0.25") },
      { MinClasses: 121, MaxClasses: 160, CommissionPercentage: dec("0.30") },
      { MinClasses: 161, MaxClasses: null, CommissionPercentage: dec("0.35") },
    ],
    IsActive: true, Bio: "Lead Pilates instructor focused on posture, rehab, and strength.",
    YearsExperience: 8, Specialties: ["Reformer", "Rehabilitation", "Posture"],
  },
  {
    _id: staff.linna, CreatedAt: iso("2026-01-05T00:00:00Z"), Name: "Linna",
    Role: "INSTRUCTOR", Email: "linna@soulpilates.test", Phone: "+84 90 100 1004",
    CommissionModel: "FIXED_HEADCOUNT", BaseSalary: dec(0), UseMarginalHeadcountTiers: false,
    HeadcountTiers: [
      { MinStudents: 1, MaxStudents: 1, RatePerStudent: dec(175000) },
      { MinStudents: 2, MaxStudents: 2, RatePerStudent: dec(200000) },
      { MinStudents: 3, MaxStudents: null, RatePerStudent: dec(250000) },
    ],
    PrivateHeadcountTiers: [
      { MinStudents: 1, MaxStudents: 1, RatePerStudent: dec(300000) },
      { MinStudents: 2, MaxStudents: null, RatePerStudent: dec(350000) },
    ],
    IsActive: true, Bio: "Group reformer specialist.",
    YearsExperience: 5, Specialties: ["Group Classes", "Reformer"],
  },
  {
    _id: staff.emma, CreatedAt: iso("2026-02-01T00:00:00Z"), Name: "Emma",
    Role: "INSTRUCTOR", Email: "emma@soulpilates.test", Phone: "+84 90 100 1005",
    CommissionModel: "PERCENTAGE_TIERED", BaseSalary: dec(2500000), GroupFlatRatePerClass: dec(50000),
    FlatPrivateCommissionPct: dec("0.30"), HasTieredPrivateCommission: false, IsActive: true,
    Bio: "Mat and private session instructor.", YearsExperience: 4, Specialties: ["Mat Pilates", "Private Training"],
  },
  {
    _id: staff.sarah, CreatedAt: iso("2026-03-01T00:00:00Z"), Name: "Sarah Admin",
    Role: "RECEPTIONIST", Email: "sarah@soulpilates.test", Phone: "+84 90 100 1006",
    CommissionModel: "FIXED_SALARY", BaseSalary: dec(5000000), IsActive: true,
  },
  {
    _id: staff.mai, CreatedAt: iso("2026-05-01T00:00:00Z"), Name: "Mai Reception",
    Role: "RECEPTIONIST", Email: "mai@soulpilates.test", Phone: "+84 90 100 1007",
    CommissionModel: "FIXED_SALARY", BaseSalary: dec(4500000), IsActive: true,
  },
  {
    _id: staff.linh, CreatedAt: iso("2026-04-12T00:00:00Z"), Name: "Linh Tran",
    Role: "FREELANCE", Email: "linh.tran@freelance.test", Phone: "+84 93 123 4567",
    CommissionModel: "FIXED_SALARY", BaseSalary: dec(0), IsActive: true,
    StudioRentalClientId: rentalClients.linh,
  },
  {
    _id: staff.maya, CreatedAt: iso("2026-04-20T00:00:00Z"), Name: "Maya Patel",
    Role: "FREELANCE", Email: "maya.patel@freelance.test", Phone: "+84 90 345 6789",
    CommissionModel: "FIXED_SALARY", BaseSalary: dec(0), IsActive: true,
    StudioRentalClientId: rentalClients.maya,
  },
  {
    _id: staff.james, CreatedAt: iso("2026-05-05T00:00:00Z"), Name: "James Carter",
    Role: "FREELANCE", Email: "james.carter@freelance.test", Phone: "+84 91 234 5678",
    CommissionModel: "FIXED_SALARY", BaseSalary: dec(0), IsActive: true,
    StudioRentalClientId: rentalClients.james,
  },
]);

target.OwnerProfiles.insertMany([
  { _id: oid(), CreatedAt: now, StaffId: staff.santino, EquitySharePercentage: dec(49), ReceivesStripePayouts: false, IsActiveOwner: true, Note: "Co-founder, operations and systems." },
  { _id: oid(), CreatedAt: now, StaffId: staff.tuan, EquitySharePercentage: dec(51), ReceivesStripePayouts: false, IsActiveOwner: true, Note: "Co-founder, studio and client relations." },
]);

const clients = [
  ["anna", "Anna Nguyen", "anna.nguyen@example.com", "+84", "901234567", "ZALO", "Vietnam", 12000000],
  ["kate", "Kate Nguyen", "kate.nguyen@example.com", "+84", "902223333", "WHATSAPP", "Vietnam", 8600000],
  ["tu", "Tu Mai", "tu.mai@example.com", "+84", "903334444", "INSTAGRAM", "Vietnam", 16800000],
  ["merlin", "Merlin Laanemets", "merlin@example.com", "+372", "5551234", "EMAIL", "Estonia", 6200000],
  ["vlad", "Vlada Petrova", "vlada@example.com", "+84", "904445555", "WHATSAPP", "Russia", 5400000],
  ["angela", "Angelica Dardevall", "angelica@example.com", "+46", "705551234", "INSTAGRAM", "Sweden", 19800000],
  ["que", "Que Anh", "que.anh@example.com", "+84", "905556666", "ZALO", "Vietnam", 3400000],
  ["evelyn", "Evelyn Pham", "evelyn@example.com", "+84", "906667777", "FACEBOOK", "Vietnam", 7600000],
  ["olga", "Olga Petrova", "olga@example.com", "+7", "9112223344", "WHATSAPP", "Russia", 9000000],
  ["harry", "Harry Le", "harry@example.com", "+84", "907778888", "SMS", "Vietnam", 2800000],
  ["lauren", "Lauren B.", "lauren@example.com", "+1", "4155550188", "EMAIL", "USA", 11000000],
  ["nikki", "Nikki Collins", "nikki@example.com", "+61", "412555111", "INSTAGRAM", "Australia", 4200000],
];
const clientIds = {};
target.Clients.insertMany(clients.map((c, i) => {
  const id = oid();
  clientIds[c[0]] = id;
  return {
    _id: id, CreatedAt: daysFrom(iso("2026-01-01T00:00:00Z"), i * 9),
    FullName: c[1], Email: c[2], PhoneCountryCode: c[3], PhoneNumber: c[4],
    ContactPlatform: c[5], CountryOfOrigin: c[6], InternalNotes: i % 3 === 0 ? "Demo client: prefers morning sessions." : "",
    MedicalHistory: i % 4 === 0 ? "Minor lower-back sensitivity." : "",
    Tags: i % 2 === 0 ? ["Active", "Package holder"] : ["Drop-in"],
    FirstVisitDate: daysFrom(iso("2026-01-15T00:00:00Z"), i * 5),
    LifetimeValue: dec(c[7]), RetentionRemindersOptedOut: false,
  };
}));
target.Clients.insertMany([
  { _id: rentalClients.linh, CreatedAt: iso("2026-04-12T00:00:00Z"), FullName: "Studio Rental - Linh Tran", Email: "linh.tran@freelance.test", PhoneCountryCode: "+84", PhoneNumber: "931234567", ContactPlatform: "WHATSAPP", CountryOfOrigin: "Vietnam", IsStudioRentalProfile: true, StudioRentalStaffId: staff.linh, LifetimeValue: dec(7500000), Tags: ["Studio Rental"] },
  { _id: rentalClients.maya, CreatedAt: iso("2026-04-20T00:00:00Z"), FullName: "Studio Rental - Maya Patel", Email: "maya.patel@freelance.test", PhoneCountryCode: "+84", PhoneNumber: "903456789", ContactPlatform: "WHATSAPP", CountryOfOrigin: "Vietnam", IsStudioRentalProfile: true, StudioRentalStaffId: staff.maya, LifetimeValue: dec(3000000), Tags: ["Studio Rental"] },
  { _id: rentalClients.james, CreatedAt: iso("2026-05-05T00:00:00Z"), FullName: "Studio Rental - James Carter", Email: "james.carter@freelance.test", PhoneCountryCode: "+84", PhoneNumber: "912345678", ContactPlatform: "EMAIL", CountryOfOrigin: "USA", IsStudioRentalProfile: true, StudioRentalStaffId: staff.james, LifetimeValue: dec(6000000), Tags: ["Studio Rental"] },
]);

const product = {
  group10: oid(), group20: oid(), private10: oid(), dropGroup: oid(), dropPrivate: oid(),
  socks: oid(), bottle: oid(), rentalGroupPack: oid(), rentalPrivatePack: oid(), rentalGroupSingle: oid(), rentalPrivateSingle: oid(),
};
target.Products.insertMany([
  { _id: product.group10, CreatedAt: now, Name: "10 Group Class Pack", Type: "PACKAGE", FormatRestriction: "GROUP", Description: "Ten group reformer credits.", BasePrice: dec(2700000), TaxRate: dec(0), IsActive: true, IsFeatured: true, Credits: 10, ValidityDays: 90, MaxFreezeDays: 14 },
  { _id: product.group20, CreatedAt: now, Name: "20 Group Class Pack", Type: "PACKAGE", FormatRestriction: "GROUP", Description: "Twenty group credits for regular clients.", BasePrice: dec(5000000), TaxRate: dec(0), IsActive: true, IsFeatured: true, Credits: 20, ValidityDays: 120, MaxFreezeDays: 21 },
  { _id: product.private10, CreatedAt: now, Name: "10 Private Session Pack", Type: "PACKAGE", FormatRestriction: "PRIVATE", Description: "Ten private one-on-one sessions.", BasePrice: dec(7500000), TaxRate: dec(0), IsActive: true, IsFeatured: false, Credits: 10, ValidityDays: 120, MaxFreezeDays: 14 },
  { _id: product.dropGroup, CreatedAt: now, Name: "Drop-in Group Class", Type: "CLASS", FormatRestriction: "GROUP", Description: "Single group class.", BasePrice: dec(300000), TaxRate: dec(0), IsActive: true, Credits: 0, ValidityDays: 0, MaxFreezeDays: 0 },
  { _id: product.dropPrivate, CreatedAt: now, Name: "Drop-in Private Class", Type: "CLASS", FormatRestriction: "PRIVATE", Description: "Single private session.", BasePrice: dec(800000), TaxRate: dec(0), IsActive: true, Credits: 0, ValidityDays: 0, MaxFreezeDays: 0 },
  { _id: product.socks, CreatedAt: now, Name: "Soul Grip Socks", Type: "MERCHANDISE", FormatRestriction: "NONE", Description: "Grip socks for reformer sessions.", BasePrice: dec(180000), TaxRate: dec(10), IsActive: true, StockQuantity: 44, Sku: "SP-SOCKS", Variants: ["Black", "Cream", "Orange"] },
  { _id: product.bottle, CreatedAt: now, Name: "Soul Water Bottle", Type: "MERCHANDISE", FormatRestriction: "NONE", Description: "Reusable studio bottle.", BasePrice: dec(220000), TaxRate: dec(10), IsActive: true, StockQuantity: 18, Sku: "SP-BOTTLE", Variants: ["Matte Black", "White"] },
  { _id: product.rentalGroupPack, CreatedAt: now, Name: "Group Rental Credits - 50 Pack", Type: "FREELANCE_PACKAGE", FormatRestriction: "GROUP", Description: "Fifty group rental attendee credits.", BasePrice: dec(7500000), TaxRate: dec(0), IsActive: true, Credits: 50, ValidityDays: 365 },
  { _id: product.rentalPrivatePack, CreatedAt: now, Name: "Private Rental Credits - 20 Pack", Type: "FREELANCE_PACKAGE", FormatRestriction: "PRIVATE", Description: "Twenty private rental credits.", BasePrice: dec(6000000), TaxRate: dec(0), IsActive: true, Credits: 20, ValidityDays: 365 },
  { _id: product.rentalGroupSingle, CreatedAt: now, Name: "Single Group Studio Rental", Type: "FREELANCE_SINGLE", FormatRestriction: "GROUP", Description: "Per-head group studio rental.", BasePrice: dec(250000), TaxRate: dec(0), IsActive: true },
  { _id: product.rentalPrivateSingle, CreatedAt: now, Name: "Single Private Studio Rental", Type: "FREELANCE_SINGLE", FormatRestriction: "PRIVATE", Description: "Per-head private studio rental.", BasePrice: dec(450000), TaxRate: dec(0), IsActive: true },
]);

target.MerchandiseSkus.insertMany([
  { _id: oid(), CreatedAt: now, ProductId: product.socks, VariantColor: "Black", VariantSize: "S", Sku: "SP-SOCKS-BLK-S", StockQuantity: 14, reorderAlertLevel: 5 },
  { _id: oid(), CreatedAt: now, ProductId: product.socks, VariantColor: "Cream", VariantSize: "M", Sku: "SP-SOCKS-CRM-M", StockQuantity: 18, reorderAlertLevel: 5 },
  { _id: oid(), CreatedAt: now, ProductId: product.bottle, VariantColor: "Matte Black", VariantSize: "One-size", Sku: "SP-BOTTLE-BLK", StockQuantity: 8, reorderAlertLevel: 4 },
]);

const bp = { reformer: oid(), restore: oid(), mat: oid(), private: oid(), rentalGroup: oid(), rentalPrivate: oid() };
target.ClassBlueprints.insertMany([
  { _id: bp.reformer, CreatedAt: now, ClassName: "Reformer Flow", DifficultyLevel: "ALL_LEVELS", Format: "GROUP", FocusArea: "FULL_BODY", DurationMinutes: 60, DefaultCapacity: 10, Description: "Signature full-body reformer session.", Benefits: ["Strength", "Mobility", "Coordination"], GoodFor: ["All levels"], MuscleAreas: ["abs", "gluteal", "hamstring"], Tags: ["Reformer", "Flow"], EquipmentType: "Reformer", EquipmentTypes: ["Reformer"], IsFeatured: true, DropInPrice: dec(300000), TaxRate: dec(0), DefaultInstructorId: staff.nhi, DefaultInstructorName: "Nhi", WeeklySlots: [{ DayOfWeek: 1, TimeOfDay: "08:00" }, { DayOfWeek: 3, TimeOfDay: "18:00" }, { DayOfWeek: 5, TimeOfDay: "08:00" }], IsActive: true, DefaultIsPublic: true, ValidFrom: "2026-06-01" },
  { _id: bp.restore, CreatedAt: now, ClassName: "Core & Restore", DifficultyLevel: "BEGINNER", Format: "GROUP", FocusArea: "CORE", DurationMinutes: 60, DefaultCapacity: 8, Description: "Gentle core stability and posture work.", Benefits: ["Core stability", "Posture"], GoodFor: ["Beginners", "Desk workers"], MuscleAreas: ["abs", "lower_back"], Tags: ["Beginner", "Core"], EquipmentType: "Reformer", EquipmentTypes: ["Reformer"], IsFeatured: true, DropInPrice: dec(300000), TaxRate: dec(0), DefaultInstructorId: staff.linna, DefaultInstructorName: "Linna", WeeklySlots: [{ DayOfWeek: 2, TimeOfDay: "09:00" }, { DayOfWeek: 4, TimeOfDay: "09:00" }], IsActive: true, DefaultIsPublic: true, ValidFrom: "2026-06-01" },
  { _id: bp.mat, CreatedAt: now, ClassName: "Mat Pilates", DifficultyLevel: "INTERMEDIATE", Format: "GROUP", FocusArea: "FULL_BODY", DurationMinutes: 60, DefaultCapacity: 12, Description: "Mat strength and mobility.", Benefits: ["Control", "Mobility"], GoodFor: ["Regular clients"], MuscleAreas: ["abs", "quadriceps"], Tags: ["Mat"], EquipmentType: "Mat", EquipmentTypes: ["Mat"], IsFeatured: false, DropInPrice: dec(250000), TaxRate: dec(0), DefaultInstructorId: staff.emma, DefaultInstructorName: "Emma", WeeklySlots: [{ DayOfWeek: 2, TimeOfDay: "18:00" }, { DayOfWeek: 6, TimeOfDay: "10:00" }], IsActive: true, DefaultIsPublic: true, ValidFrom: "2026-06-01" },
  { _id: bp.private, CreatedAt: now, ClassName: "Private Session", DifficultyLevel: "ALL_LEVELS", Format: "PRIVATE", FocusArea: "FULL_BODY", DurationMinutes: 60, DefaultCapacity: 1, Description: "One-on-one private Pilates session.", Benefits: ["Personalized coaching"], GoodFor: ["Private clients"], MuscleAreas: ["abs"], Tags: ["Private"], EquipmentType: "Reformer", EquipmentTypes: ["Reformer"], IsFeatured: false, DropInPrice: dec(800000), TaxRate: dec(0), DefaultInstructorId: staff.emma, DefaultInstructorName: "Emma", WeeklySlots: [], IsActive: true, DefaultIsPublic: false, ValidFrom: "2026-06-01" },
  { _id: bp.rentalGroup, CreatedAt: now, ClassName: "Studio Rental - Group", DifficultyLevel: "ALL_LEVELS", Format: "GROUP", FocusArea: "FULL_BODY", DurationMinutes: 60, DefaultCapacity: 20, Description: "Freelance instructor group studio rental.", Tags: ["Studio Rental"], EquipmentType: "Studio", EquipmentTypes: ["Studio"], IsFeatured: false, DropInPrice: dec(0), TaxRate: dec(0), DefaultInstructorName: "Freelance Instructor", WeeklySlots: [], IsActive: true, IsFreelance: true, DefaultIsPublic: false, ValidFrom: "2026-06-01" },
  { _id: bp.rentalPrivate, CreatedAt: now, ClassName: "Studio Rental - Private", DifficultyLevel: "ALL_LEVELS", Format: "PRIVATE", FocusArea: "FULL_BODY", DurationMinutes: 60, DefaultCapacity: 4, Description: "Freelance instructor private studio rental.", Tags: ["Studio Rental"], EquipmentType: "Studio", EquipmentTypes: ["Studio"], IsFeatured: false, DropInPrice: dec(0), TaxRate: dec(0), DefaultInstructorName: "Freelance Instructor", WeeklySlots: [], IsActive: true, IsFreelance: true, DefaultIsPublic: false, ValidFrom: "2026-06-01" },
]);

const packages = {};
function addPackage(key, clientId, format, total, used, price, activated, daysValid, productId) {
  const pkgId = oid();
  const invoiceId = oid();
  const lineId = oid();
  packages[key] = pkgId;
  target.ClientPackages.insertOne({
    _id: pkgId, CreatedAt: activated, ClientId: clientId, InvoiceLineId: lineId.toString(),
    Format: format, TotalCredits: total, CreditsUsed: used, CreditsRemaining: total - used,
    ActivationDate: activated, ExpiryDate: daysValid ? daysFrom(activated, daysValid) : null,
    Status: total - used <= 0 ? "COMPLETED" : total - used <= 2 ? "LOW_BALANCE" : "ACTIVE",
    FractionalValuePerClass: dec(price / total), RetentionRemindersSent: [],
  });
  target.Invoices.insertOne({
    _id: invoiceId, CreatedAt: activated, InvoiceNumber: `INV-DEMO-${String(target.Invoices.countDocuments() + 1001)}`,
    ClientId: clientId, IssueDate: activated, TotalGross: dec(price), TotalDiscount: dec(0), TotalTax: dec(0),
    TotalNet: dec(price), Status: "PAID", PaymentMethod: "CASH",
    Notes: "Demo package purchase",
    Lines: [{ _id: lineId, CreatedAt: activated, InvoiceId: invoiceId, ProductId: productId, Quantity: 1, UnitPrice: dec(price), LineDiscount: dec(0), LineTotal: dec(price), ProductTypeSnapshot: "PACKAGE" }],
  });
  target.Payments.insertOne({ _id: oid(), CreatedAt: activated, InvoiceId: invoiceId, PaymentDate: activated, AmountPaid: dec(price), PaymentMethod: "CASH" });
}

addPackage("anna", clientIds.anna, "GROUP", 20, 8, 5000000, iso("2026-06-02T04:00:00Z"), 120, product.group20);
addPackage("kate", clientIds.kate, "GROUP", 10, 4, 2700000, iso("2026-06-05T04:00:00Z"), 90, product.group10);
addPackage("tu", clientIds.tu, "PRIVATE", 10, 3, 7500000, iso("2026-06-07T04:00:00Z"), 120, product.private10);
addPackage("merlin", clientIds.merlin, "GROUP", 10, 9, 2700000, iso("2026-06-10T04:00:00Z"), 90, product.group10);
addPackage("vlad", clientIds.vlad, "GROUP", 10, 1, 2700000, iso("2026-06-12T04:00:00Z"), 90, product.group10);
addPackage("angela", clientIds.angela, "PRIVATE", 10, 2, 7500000, iso("2026-06-15T04:00:00Z"), 120, product.private10);
addPackage("que", clientIds.que, "GROUP", 10, 10, 2700000, iso("2026-05-01T04:00:00Z"), 90, product.group10);
addPackage("evelyn", clientIds.evelyn, "GROUP", 20, 14, 5000000, iso("2026-05-20T04:00:00Z"), 120, product.group20);
addPackage("linhRental", rentalClients.linh, "GROUP", 50, 14, 7500000, iso("2026-06-03T04:00:00Z"), 365, product.rentalGroupPack);
addPackage("mayaRental", rentalClients.maya, "PRIVATE", 20, 4, 6000000, iso("2026-06-06T04:00:00Z"), 365, product.rentalPrivatePack);

const sessions = [];
const attendances = [];
function addSession(start, blueprintId, className, format, instructorId, instructorName, capacity, booked, status, clientKeys) {
  const sessionId = oid();
  const startDate = iso(start);
  const endDate = new Date(startDate);
  endDate.setUTCHours(endDate.getUTCHours() + 1);
  sessions.push({
    _id: sessionId, CreatedAt: startDate, ClassBlueprintId: blueprintId, InstructorId: instructorId,
    StartTime: startDate, EndTime: endDate, Capacity: capacity, CurrentBookings: booked,
    Status: status, IsPublic: true, ClassName: className, FocusArea: "FULL_BODY",
    DifficultyLevel: "ALL_LEVELS", Format: format, InstructorName: instructorName,
    EquipmentType: format === "PRIVATE" ? "Reformer" : "Reformer",
    EquipmentTypes: ["Reformer"], Tags: [format === "PRIVATE" ? "Private" : "Group"],
    Origin: "MANUAL", DropInPrice: format === "PRIVATE" ? dec(800000) : dec(300000),
  });
  clientKeys.forEach((key, idx) => {
    const clientId = clientIds[key];
    if (!clientId) return;
    attendances.push({
      _id: oid(), CreatedAt: startDate, CalendarSessionId: sessionId, ClientId: clientId,
      PackageInstanceId: packages[key] || null, Status: status === "COMPLETED" ? "CHECKED_IN" : "BOOKED",
      IsFreeClass: false, CountsTowardsCommission: true, BookedAt: daysFrom(startDate, -3),
      BookingReference: `SP-DEMO-${String(attendances.length + 1).padStart(4, "0")}`,
      ClientName: clients.find(c => c[0] === key)?.[1] || key, ClientPhone: null, ClientEmail: null,
      BookingSource: idx % 2 === 0 ? "ADMIN" : "ONLINE", PaymentMethod: packages[key] ? "PACKAGE_CREDIT" : "PAY_AT_STUDIO",
      AmountPaid: dec(0), AmountDueAtStudio: packages[key] ? dec(0) : dec(format === "PRIVATE" ? 800000 : 300000),
      Quantity: idx === 0 && format === "GROUP" ? 2 : 1, RemindersSent: [],
    });
  });
}

[
  ["2026-06-03T01:00:00Z", bp.reformer, "Reformer Flow", "GROUP", staff.nhi, "Nhi", 10, 8, "COMPLETED", ["anna", "kate", "vlad", "olga", "lauren", "nikki"]],
  ["2026-06-05T11:00:00Z", bp.private, "Private Session", "PRIVATE", staff.emma, "Emma", 1, 1, "COMPLETED", ["tu"]],
  ["2026-06-08T02:00:00Z", bp.restore, "Core & Restore", "GROUP", staff.linna, "Linna", 8, 7, "COMPLETED", ["anna", "kate", "merlin", "evelyn", "que"]],
  ["2026-06-10T11:00:00Z", bp.mat, "Mat Pilates", "GROUP", staff.emma, "Emma", 12, 10, "COMPLETED", ["vlad", "angela", "harry", "lauren", "nikki"]],
  ["2026-06-12T01:00:00Z", bp.reformer, "Reformer Flow", "GROUP", staff.nhi, "Nhi", 10, 9, "COMPLETED", ["anna", "kate", "tu", "merlin", "olga", "evelyn"]],
  ["2026-06-17T01:00:00Z", bp.reformer, "Reformer Flow", "GROUP", staff.nhi, "Nhi", 10, 6, "COMPLETED", ["anna", "vlad", "que", "lauren"]],
  ["2026-06-19T10:00:00Z", bp.private, "Private Session", "PRIVATE", staff.emma, "Emma", 1, 1, "COMPLETED", ["angela"]],
  ["2026-06-22T02:00:00Z", bp.restore, "Core & Restore", "GROUP", staff.linna, "Linna", 8, 8, "COMPLETED", ["kate", "merlin", "evelyn", "olga", "nikki"]],
  ["2026-06-24T11:00:00Z", bp.mat, "Mat Pilates", "GROUP", staff.emma, "Emma", 12, 7, "COMPLETED", ["anna", "tu", "harry", "lauren"]],
  ["2026-07-01T01:00:00Z", bp.reformer, "Reformer Flow", "GROUP", staff.nhi, "Nhi", 10, 5, "SCHEDULED", ["anna", "kate", "vlad"]],
  ["2026-07-02T02:00:00Z", bp.restore, "Core & Restore", "GROUP", staff.linna, "Linna", 8, 4, "SCHEDULED", ["merlin", "evelyn", "que"]],
  ["2026-07-03T10:00:00Z", bp.private, "Private Session", "PRIVATE", staff.emma, "Emma", 1, 1, "SCHEDULED", ["angela"]],
].forEach(args => addSession(...args));

function addFreelanceSession(start, format, rentalStaffId, rentalName, headcount, billingMode, rentalPackageId, invoicePaid) {
  const sessionId = oid();
  const startDate = iso(start);
  const endDate = new Date(startDate);
  endDate.setUTCHours(endDate.getUTCHours() + 1);
  let invoiceId = null;
  let charge = format === "PRIVATE" ? 450000 * headcount : 250000 * headcount;
  if (billingMode === "FIXED_FEE") {
    invoiceId = oid();
    const lineId = oid();
    const linkedClient = rentalStaffId.valueOf() === staff.james.valueOf() ? rentalClients.james : rentalClients.maya;
    target.Invoices.insertOne({
      _id: invoiceId, CreatedAt: startDate, InvoiceNumber: `INV-RENT-${String(target.Invoices.countDocuments() + 2001)}`,
      ClientId: linkedClient, IssueDate: startDate, TotalGross: dec(charge), TotalDiscount: dec(0), TotalTax: dec(0), TotalNet: dec(charge),
      Status: invoicePaid ? "PAID" : "PENDING", PaymentMethod: invoicePaid ? "CASH" : null, Notes: "Demo single-class studio rental",
      Lines: [{ _id: lineId, CreatedAt: startDate, InvoiceId: invoiceId, ProductId: format === "PRIVATE" ? product.rentalPrivateSingle : product.rentalGroupSingle, Quantity: headcount, UnitPrice: dec(format === "PRIVATE" ? 450000 : 250000), LineDiscount: dec(0), LineTotal: dec(charge), CalendarSessionId: sessionId, ProductTypeSnapshot: "FREELANCE_SINGLE" }],
    });
    if (invoicePaid) target.Payments.insertOne({ _id: oid(), CreatedAt: startDate, InvoiceId: invoiceId, PaymentDate: startDate, AmountPaid: dec(charge), PaymentMethod: "CASH" });
  }
  sessions.push({
    _id: sessionId, CreatedAt: startDate, ClassBlueprintId: format === "PRIVATE" ? bp.rentalPrivate : bp.rentalGroup,
    InstructorId: rentalStaffId, StartTime: startDate, EndTime: endDate,
    Capacity: format === "PRIVATE" ? 4 : 20, CurrentBookings: headcount, Status: startDate < now ? "COMPLETED" : "SCHEDULED",
    IsPublic: false, ClassName: format === "PRIVATE" ? "Private Studio Rental" : "Group Studio Rental",
    FocusArea: "FULL_BODY", DifficultyLevel: "ALL_LEVELS", Format: format, InstructorName: rentalName,
    EquipmentType: "Studio", EquipmentTypes: ["Studio"], Tags: ["Studio Rental"], Origin: "FREELANCE",
    IsFreelance: true, FreelanceStaffId: rentalStaffId, FreelancePackageId: rentalPackageId ? rentalPackageId.toString() : null,
    FreelanceHeadcount: headcount, FreelanceFormat: format, FreelanceBillingMode: billingMode,
    FreelanceInvoiceId: invoiceId, FreelanceChargeAmount: billingMode === "FIXED_FEE" ? dec(charge) : null,
    DropInPrice: dec(0),
  });
}
addFreelanceSession("2026-06-06T07:00:00Z", "GROUP", staff.linh, "Linh Tran", 8, "CREDITS", packages.linhRental, true);
addFreelanceSession("2026-06-13T07:00:00Z", "GROUP", staff.linh, "Linh Tran", 6, "CREDITS", packages.linhRental, true);
addFreelanceSession("2026-06-18T09:00:00Z", "PRIVATE", staff.maya, "Maya Patel", 2, "CREDITS", packages.mayaRental, true);
addFreelanceSession("2026-06-25T08:00:00Z", "GROUP", staff.james, "James Carter", 9, "FIXED_FEE", null, true);
addFreelanceSession("2026-07-04T08:00:00Z", "PRIVATE", staff.james, "James Carter", 2, "FIXED_FEE", null, false);

target.CalendarSessions.insertMany(sessions);
target.Attendances.insertMany(attendances);

function addSale(clientId, productId, productType, qty, unit, date, method) {
  const invoiceId = oid();
  const lineId = oid();
  const total = qty * unit;
  target.Invoices.insertOne({
    _id: invoiceId, CreatedAt: date, InvoiceNumber: `INV-DEMO-${String(target.Invoices.countDocuments() + 3001)}`,
    ClientId: clientId, IssueDate: date, TotalGross: dec(total), TotalDiscount: dec(0), TotalTax: dec(0), TotalNet: dec(total),
    Status: "PAID", PaymentMethod: method, Notes: "Demo POS sale",
    Lines: [{ _id: lineId, CreatedAt: date, InvoiceId: invoiceId, ProductId: productId, Quantity: qty, UnitPrice: dec(unit), LineDiscount: dec(0), LineTotal: dec(total), ProductTypeSnapshot: productType }],
  });
  target.Payments.insertOne({ _id: oid(), CreatedAt: date, InvoiceId: invoiceId, PaymentDate: date, AmountPaid: dec(total), PaymentMethod: method });
}
addSale(clientIds.olga, product.group20, "PACKAGE", 1, 5000000, iso("2026-06-18T04:00:00Z"), "BANK_TRANSFER");
addSale(clientIds.harry, product.group10, "PACKAGE", 1, 2700000, iso("2026-06-20T04:00:00Z"), "CASH");
addSale(clientIds.lauren, product.socks, "MERCHANDISE", 2, 180000, iso("2026-06-21T04:00:00Z"), "CASH");
addSale(clientIds.nikki, product.bottle, "MERCHANDISE", 1, 220000, iso("2026-06-23T04:00:00Z"), "CARD");

target.Expenses.insertMany([
  { _id: oid(), CreatedAt: now, Category: "Rent", Description: "Studio rent - June", Amount: dec(28000000), DateIncurred: iso("2026-06-01T00:00:00Z"), Type: "OPEX", PaidBy: "COMPANY", EnteredByUserId: "system", Frequency: "MONTHLY", PaidStatus: "PAID", PaymentMethod: "BANK_TRANSFER", VendorName: "Studio Landlord", FundSource: "OPERATIONS", ReimbursementSettled: false },
  { _id: oid(), CreatedAt: now, Category: "Utilities", Description: "Electricity and water", Amount: dec(4200000), DateIncurred: iso("2026-06-12T00:00:00Z"), Type: "OPEX", PaidBy: "COMPANY", EnteredByUserId: "system", Frequency: "MONTHLY", PaidStatus: "PAID", PaymentMethod: "BANK_TRANSFER", VendorName: "Da Nang Utilities", FundSource: "OPERATIONS", ReimbursementSettled: false },
  { _id: oid(), CreatedAt: now, Category: "Marketing & Advertising", Description: "Instagram ads and content boost", Amount: dec(3500000), DateIncurred: iso("2026-06-15T00:00:00Z"), Type: "OPEX", PaidBy: "COMPANY", EnteredByUserId: "system", Frequency: "MONTHLY", PaidStatus: "PAID", PaymentMethod: "CARD", VendorName: "Meta", FundSource: "MARKETING", ReimbursementSettled: false },
  { _id: oid(), CreatedAt: now, Category: "Cleaning & Maintenance", Description: "Reformer deep cleaning", Amount: dec(1800000), DateIncurred: iso("2026-06-16T00:00:00Z"), Type: "OPEX", PaidBy: "COMPANY", EnteredByUserId: "system", Frequency: "ONE_TIME", PaidStatus: "PAID", PaymentMethod: "CASH", VendorName: "Clean Studio Co", FundSource: "OPERATIONS", ReimbursementSettled: false },
  { _id: oid(), CreatedAt: now, Category: "Supplies", Description: "Reception snacks and towels", Amount: dec(650000), DateIncurred: iso("2026-06-22T00:00:00Z"), Type: "OPEX", PaidBy: "STAFF", StaffName: "Sarah Admin", EnteredByUserId: "system", Frequency: "ONE_TIME", PaidStatus: "PAID", PaymentMethod: "CASH", VendorName: "Mega Market", FundSource: "OPERATIONS", ReimbursementSettled: false },
]);

for (let day = 1; day <= 29; day++) {
  const completed = day % 6 === 0 ? dailyTasks.slice(0, 5) : dailyTasks;
  target.ReceptionistDailyTaskLogs.insertOne({
    _id: oid(), CreatedAt: iso(`2026-06-${String(day).padStart(2, "0")}T10:00:00Z`),
    StaffId: staff.sarah, StaffNameSnapshot: "Sarah Admin", DateKey: `2026-06-${String(day).padStart(2, "0")}`,
    Year: 2026, Month: 6, CompletedTaskIds: completed.map(t => t._id),
  });
}
target.ReceptionistKpiMonthOverrides.insertOne({
  _id: oid(), CreatedAt: now, Year: 2026, Month: 6, KpiEnabled: true, GoogleReviewCount: 32,
  Note: "Demo month: KPI enabled with mid/high progress.",
});

target.PayrollRuns.insertOne({
  _id: oid(), CreatedAt: now, PeriodStart: iso("2026-06-01T00:00:00Z"), PeriodEnd: iso("2026-06-30T23:59:59Z"),
  TotalPayroll: dec(27940000), RunDate: now,
  Results: [
    { InstructorId: staff.nhi, InstructorNameSnapshot: "Nhi", CommissionModelSnapshot: "PERCENTAGE_TIERED", BaseSalarySnapshot: dec(5000000), GroupFlatRatePerClassSnapshot: dec(40000), GroupRatePerHeadSnapshot: dec(10000), RatePerHeadSnapshot: dec(0), PrivateRatePerHeadSnapshot: dec(0), HasTieredPrivateCommissionSnapshot: true, FlatPrivateCommissionPctSnapshot: dec("0.25"), UseMarginalHeadcountTiersSnapshot: true, TiersSnapshot: [], HeadcountTiersSnapshot: [], PrivateHeadcountTiersSnapshot: [], BaseSalaryAmount: dec(5000000), TotalGroupClasses: 4, GroupClassEarnings: dec(520000), TotalPrivateClasses: 0, PrivateClassEarnings: dec(0), TotalPay: dec(5520000) },
    { InstructorId: staff.linna, InstructorNameSnapshot: "Linna", CommissionModelSnapshot: "FIXED_HEADCOUNT", BaseSalarySnapshot: dec(0), GroupFlatRatePerClassSnapshot: dec(0), GroupRatePerHeadSnapshot: dec(0), RatePerHeadSnapshot: dec(0), PrivateRatePerHeadSnapshot: dec(0), HasTieredPrivateCommissionSnapshot: false, FlatPrivateCommissionPctSnapshot: dec("0.5"), UseMarginalHeadcountTiersSnapshot: false, TiersSnapshot: [], HeadcountTiersSnapshot: [], PrivateHeadcountTiersSnapshot: [], BaseSalaryAmount: dec(0), TotalGroupClasses: 2, GroupClassEarnings: dec(3500000), TotalPrivateClasses: 0, PrivateClassEarnings: dec(0), TotalPay: dec(3500000) },
    { InstructorId: staff.emma, InstructorNameSnapshot: "Emma", CommissionModelSnapshot: "PERCENTAGE_TIERED", BaseSalarySnapshot: dec(2500000), GroupFlatRatePerClassSnapshot: dec(50000), GroupRatePerHeadSnapshot: dec(0), RatePerHeadSnapshot: dec(0), PrivateRatePerHeadSnapshot: dec(0), HasTieredPrivateCommissionSnapshot: false, FlatPrivateCommissionPctSnapshot: dec("0.30"), UseMarginalHeadcountTiersSnapshot: true, TiersSnapshot: [], HeadcountTiersSnapshot: [], PrivateHeadcountTiersSnapshot: [], BaseSalaryAmount: dec(2500000), TotalGroupClasses: 2, GroupClassEarnings: dec(100000), TotalPrivateClasses: 2, PrivateClassEarnings: dec(480000), TotalPay: dec(3080000) },
  ],
});

target.StaffPayables.insertMany([
  { _id: oid(), CreatedAt: now, StaffName: "Nhi", Year: 2026, Month: 6, SalaryAmount: dec(5000000), ReimbursementAmount: dec(0), CommissionAmount: dec(520000), BonusAmount: dec(0), ReceptionistAttendanceCommissionAmount: dec(0), ReceptionistKpiBonusAmount: dec(0), TotalPayable: dec(5520000), PaidStatus: "PENDING" },
  { _id: oid(), CreatedAt: now, StaffName: "Linna", Year: 2026, Month: 6, SalaryAmount: dec(0), ReimbursementAmount: dec(0), CommissionAmount: dec(3500000), BonusAmount: dec(0), ReceptionistAttendanceCommissionAmount: dec(0), ReceptionistKpiBonusAmount: dec(0), TotalPayable: dec(3500000), PaidStatus: "PENDING" },
  { _id: oid(), CreatedAt: now, StaffName: "Emma", Year: 2026, Month: 6, SalaryAmount: dec(2500000), ReimbursementAmount: dec(0), CommissionAmount: dec(580000), BonusAmount: dec(0), ReceptionistAttendanceCommissionAmount: dec(0), ReceptionistKpiBonusAmount: dec(0), TotalPayable: dec(3080000), PaidStatus: "PENDING" },
  { _id: oid(), CreatedAt: now, StaffName: "Sarah Admin", Year: 2026, Month: 6, SalaryAmount: dec(5000000), ReimbursementAmount: dec(650000), CommissionAmount: dec(0), BonusAmount: dec(0), ReceptionistAttendanceCommissionAmount: dec(420000), ReceptionistKpiBonusAmount: dec(3600000), TotalPayable: dec(9670000), PaidStatus: "PENDING" },
  { _id: oid(), CreatedAt: now, StaffName: "Mai Reception", Year: 2026, Month: 6, SalaryAmount: dec(4500000), ReimbursementAmount: dec(0), CommissionAmount: dec(0), BonusAmount: dec(0), ReceptionistAttendanceCommissionAmount: dec(420000), ReceptionistKpiBonusAmount: dec(0), TotalPayable: dec(4920000), PaidStatus: "PENDING" },
]);

target.MonthlyWashouts.insertOne({
  _id: oid(), CreatedAt: now, Month: 6, Year: 2026,
  TotalSalesRevenue: dec(62980000), TotalEarnedRevenue: dec(18800000), TotalPayroll: dec(26790000),
  TotalFixedExpenses: dec(34650000), TotalCapitalDepreciation: dec(0),
  TotalNetBeforeAllocations: dec(15340000), MarketingAllocation: dec(1227200), SavingsAllocation: dec(3374800), OwnersPool: dec(10738000),
  MarketingPercentageApplied: dec(8), SavingsPercentageApplied: dec(22), OwnersPercentageApplied: dec(70),
  RevenueByCategory: { PACKAGE: dec(47900000), MERCHANDISE: dec(580000), FREELANCE_PACKAGE: dec(13500000), FREELANCE_SINGLE: dec(2250000), CLASS: dec(0) },
  RevenueByMethod: { CASH: dec(27260000), BANK_TRANSFER: dec(32650000), CARD: dec(220000) },
  NetIncome: dec(15340000), TotalReferralCommissions: dec(0), Locked: false, CalculatedAt: now,
});
target.OwnerDistributions.insertMany([
  { _id: oid(), CreatedAt: now, OwnerStaffId: staff.santino, Year: 2026, Month: 6, OwnersPoolAmount: dec(10738000), EquityShareAtTime: dec(49), AllocationShare: dec(5261620), SalaryAmount: dec(5000000), StripeDeduction: dec(0), ReimbursementAmount: dec(0), CommissionAmount: dec(0), BonusAmount: dec(0), LoanAdjustment: dec(0), TotalPayable: dec(10261620), PaidStatus: "PENDING" },
  { _id: oid(), CreatedAt: now, OwnerStaffId: staff.tuan, Year: 2026, Month: 6, OwnersPoolAmount: dec(10738000), EquityShareAtTime: dec(51), AllocationShare: dec(5476380), SalaryAmount: dec(0), StripeDeduction: dec(0), ReimbursementAmount: dec(0), CommissionAmount: dec(0), BonusAmount: dec(0), LoanAdjustment: dec(0), TotalPayable: dec(5476380), PaidStatus: "PENDING" },
]);

target.MonthlyAllocationOverrides.insertOne({
  _id: oid(), CreatedAt: now, Year: 2026, Month: 6,
  MarketingPercentage: dec(8), SavingsPercentage: dec(22), OwnersPercentage: dec(70),
  Note: "Demo month override.",
});

target.Partners.insertOne({
  _id: oid(), CreatedAt: now, Name: "An Thu Wellness Hotel", ContactName: "An Thu", Email: "partner@example.com",
  Phone: "+84 90 777 8888", IsActive: true, Notes: "Demo referral partner.",
});

target.createCollection("DemoSeedMetadata");
target.DemoSeedMetadata.insertOne({
  CreatedAt: now,
  Description: "Full CRM demo database refreshed by Codex on 2026-06-30.",
  LoginNote: "Admin user is recreated by the backend AdminSeederHostedService after backend restart.",
});

print("Demo database seeded.");
[
  "Settings", "Staff", "Clients", "Products", "ClassBlueprints", "CalendarSessions",
  "Attendances", "ClientPackages", "Invoices", "Payments", "Expenses",
  "ReceptionistDailyTaskLogs", "MonthlyWashouts", "OwnerDistributions", "StaffPayables",
].forEach(name => print(`${name}: ${target.getCollection(name).countDocuments()}`));
