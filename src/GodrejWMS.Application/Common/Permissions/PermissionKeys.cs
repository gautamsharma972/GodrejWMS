namespace GodrejWMS.Application.Common.Permissions;

/// <summary>
/// The fixed catalog of permission keys the app understands, grouped by module per spec section 8.
/// Which keys exist is a code concern (a new permission type is a feature, not configuration); which
/// roles hold which key is entirely data-driven via <see cref="GodrejWMS.Domain.Entities.RolePermission"/>
/// and editable by Superadmin on the Role &amp; Permission Management screen without a code change.
/// </summary>
public static class PermissionKeys
{
    public static class Menu
    {
        public const string ViewDashboard = "Menu.ViewDashboard";
        public const string ViewInward = "Menu.ViewInward";
        public const string ViewInwardNoPkm = "Menu.ViewInwardNoPkm";
        public const string ViewPullout = "Menu.ViewPullout";
        public const string ViewInventoryMaster = "Menu.ViewInventoryMaster";
        public const string ViewInventoryAdjustments = "Menu.ViewInventoryAdjustments";
        public const string ViewMaterialConversion = "Menu.ViewMaterialConversion";
        public const string ViewCycleCount = "Menu.ViewCycleCount";
        public const string ViewRacks = "Menu.ViewRacks";
        /// <summary>The Warehouse 3D view (web page and mobile app screen).</summary>
        public const string ViewWarehouse3D = "Menu.ViewWarehouse3D";
        public const string ViewLocations = "Menu.ViewLocations";
        public const string ViewMaterials = "Menu.ViewMaterials";
        public const string ViewInventoryMovement = "Menu.ViewInventoryMovement";
        public const string ViewAuditTrail = "Menu.ViewAuditTrail";
        public const string ViewReports = "Menu.ViewReports";
        public const string ViewOrgMasters = "Menu.ViewOrgMasters";
        public const string ViewProductMasters = "Menu.ViewProductMasters";
        public const string ViewUserManagement = "Menu.ViewUserManagement";
    }

    public static class Inward
    {
        public const string Create = "Inward.Create";
        public const string View = "Inward.View";
        public const string Edit = "Inward.Edit";
        public const string Putaway = "Inward.Putaway";
        public const string Confirm = "Inward.Confirm";
        public const string Reject = "Inward.Reject";
        public const string Reallocate = "Inward.Reallocate";
        public const string AssignPkm = "Inward.AssignPkm";

        /// <summary>Lets a user put a ground-floor-only design type on an upper-level location by hand.</summary>
        public const string OverrideGroundFloor = "Inward.OverrideGroundFloor";
        /// <summary>See the Pending Inward list (uploaded GRNs not initiated yet).</summary>
        public const string ViewPending = "Inward.ViewPending";
        /// <summary>Initiate Unloading: runs the put-away of a pending GRN (what an upload used to do at once).</summary>
        public const string InitiateUnloading = "Inward.InitiateUnloading";
        /// <summary>Refresh Put-away on a GRN (re-plans the put-aways nobody has submitted yet).</summary>
        public const string RefreshPutaway = "Inward.RefreshPutaway";
    }

    public static class Pullout
    {
        public const string Create = "Pullout.Create";
        public const string View = "Pullout.View";
        public const string Edit = "Pullout.Edit";
        public const string Pick = "Pullout.Pick";
        public const string Confirm = "Pullout.Confirm";
        public const string Reject = "Pullout.Reject";

        /// <summary>Maps brands to pickers (who sees which brands on "My List" of the Consolidated Pick-list).</summary>
        public const string AssignBrandPickers = "Pullout.AssignBrandPickers";
        /// <summary>See the Pending Pull-out list (uploaded pull-outs not initiated yet).</summary>
        public const string ViewPending = "Pullout.ViewPending";
        /// <summary>Initiate Loading: runs FIFO and deducts the picks of a pending pull-out (what an upload used to do at once).</summary>
        public const string InitiateLoading = "Pullout.InitiateLoading";
        /// <summary>Refresh Pick on a pull-out (re-chooses the picks nobody has submitted yet).</summary>
        public const string RefreshPick = "Pullout.RefreshPick";
    }

    public static class Inventory
    {
        public const string View = "Inventory.View";
        public const string Import = "Inventory.Import";
        public const string Adjust = "Inventory.Adjust";
        public const string ApproveAdjustment = "Inventory.ApproveAdjustment";
        public const string ConvertMaterial = "Inventory.ConvertMaterial";
        public const string ApproveMaterialConversion = "Inventory.ApproveMaterialConversion";
        public const string Move = "Inventory.Move";
        public const string ManageLocations = "Inventory.ManageLocations";
        public const string ManageRacks = "Inventory.ManageRacks";
    }

    public static class CycleCount
    {
        public const string Schedule = "CycleCount.Schedule";
        public const string ManageSchedule = "CycleCount.ManageSchedule";
        public const string Perform = "CycleCount.Perform";
        public const string Submit = "CycleCount.Submit";
        public const string Review = "CycleCount.Review";
        public const string Reports = "CycleCount.Reports";
    }

    public static class Masters
    {
        public const string View = "Masters.View";
        public const string Create = "Masters.Create";
        public const string Edit = "Masters.Edit";
        public const string Deactivate = "Masters.Deactivate";
        public const string Delete = "Masters.Delete";
    }

    public static class Reports
    {
        public const string View = "Reports.View";
        public const string Export = "Reports.Export";
        /// <summary>The Productivity Analysis dashboard (turnaround times user by user) and its settings.</summary>
        public const string Productivity = "Reports.Productivity";
    }

    /// <summary>Separately priced AI features. Each exists only while a Platform Admin has switched it on for the organization.</summary>
    public static class Ai
    {
        /// <summary>The AI Chat: questions, tables, charts, exports, drafts. It never saves data on its own.</summary>
        public const string Chat = "Ai.Chat";
        /// <summary>Uploads run from the chat (inward, materials, pullout) - each previewed and confirmed by the user.</summary>
        public const string Imports = "Ai.Imports";
    }

    public static class AuditTrail
    {
        public const string View = "AuditTrail.View";
    }

    public static class Users
    {
        public const string View = "Users.View";
        public const string ManageAccounts = "Users.ManageAccounts";
        public const string Edit = "Users.Edit";
        public const string Delete = "Users.Delete";
        public const string AssignRoleAndScope = "Users.AssignRoleAndScope";
        public const string ConfigurePermissions = "Users.ConfigurePermissions";
        public const string ResetPassword = "Users.ResetPassword";
    }

    /// <summary>Every key above, for seeding and for rendering the full matrix.</summary>
    public static readonly IReadOnlyList<string> All =
    [
        Menu.ViewDashboard, Menu.ViewInward, Menu.ViewInwardNoPkm, Menu.ViewPullout, Menu.ViewInventoryMaster, Menu.ViewInventoryAdjustments, Menu.ViewMaterialConversion,        Menu.ViewRacks, Menu.ViewWarehouse3D, Menu.ViewLocations, Menu.ViewMaterials, Menu.ViewInventoryMovement,
        Menu.ViewCycleCount, Menu.ViewAuditTrail, Menu.ViewReports, Menu.ViewOrgMasters, Menu.ViewProductMasters, Menu.ViewUserManagement,
        Inward.Create, Inward.View, Inward.Edit, Inward.Putaway, Inward.Confirm, Inward.Reject, Inward.Reallocate, Inward.AssignPkm, Inward.OverrideGroundFloor, Inward.ViewPending, Inward.InitiateUnloading, Inward.RefreshPutaway,
        Pullout.Create, Pullout.View, Pullout.Edit, Pullout.Pick, Pullout.Confirm, Pullout.Reject, Pullout.AssignBrandPickers, Pullout.ViewPending, Pullout.InitiateLoading, Pullout.RefreshPick,
        Inventory.View, Inventory.Import, Inventory.Adjust, Inventory.ApproveAdjustment, Inventory.ConvertMaterial, Inventory.ApproveMaterialConversion, Inventory.Move, Inventory.ManageLocations, Inventory.ManageRacks,
        Masters.View, Masters.Create, Masters.Edit, Masters.Deactivate, Masters.Delete,
        CycleCount.Schedule, CycleCount.ManageSchedule, CycleCount.Perform, CycleCount.Submit, CycleCount.Review, CycleCount.Reports,
        Reports.View, Reports.Export, Reports.Productivity,
        Ai.Chat, Ai.Imports,
        AuditTrail.View,
        Users.View, Users.ManageAccounts, Users.Edit, Users.Delete, Users.AssignRoleAndScope, Users.ConfigurePermissions, Users.ResetPassword
    ];
}
