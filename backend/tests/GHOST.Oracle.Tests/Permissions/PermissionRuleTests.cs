using GHOST.Domain.Entities;
using GHOST.Domain.Enums;
using GHOST.Domain.Exceptions;
using GHOST.Oracle;
using GHOST.Oracle.Tests.Support;

namespace GHOST.Oracle.Tests.Permissions;

/// <summary>
/// Permission rules that live in the domain, category "Permissions": only an admin may void a late session, only the
/// owner of an invoice in his own shift may refund it, a special price needs a named person and can only be set at the
/// start, and only an open debt can be corrected.
/// </summary>
public sealed class PermissionRuleTests
{
    [Fact]
    public void A_staff_member_cannot_void_a_session_after_the_free_window()
    {
        var session = new GHOST.Domain.Entities.Session(TestWorld.Staff, Guid.NewGuid(), PlayType.Single, 40m);
        var late = session.StartedAt.AddMinutes(10);

        Assert.Throws<BusinessRuleValidationException>(() =>
            session.CancelOrVoid(TestWorld.Staff, SessionCancelReason.Other, "سبب", PolicyRules.FreeCancelWindow, actorIsAdmin: false, late));
        session.CancelOrVoid(TestWorld.Admin, SessionCancelReason.Other, "سبب", PolicyRules.FreeCancelWindow, actorIsAdmin: true, late);
        Assert.True(session.IsVoided);
    }

    [Fact]
    public void A_special_price_needs_a_named_person_and_can_only_be_set_when_the_session_starts()
    {
        var session = new GHOST.Domain.Entities.Session(TestWorld.Staff, Guid.NewGuid(), PlayType.Single, 40m);
        Assert.Throws<BusinessRuleValidationException>(() => session.MarkSpecialAtStart(Guid.Empty));

        session.TransferToDevice(Guid.NewGuid(), PlayType.Multi, 60m);
        Assert.Throws<BusinessRuleValidationException>(() => session.MarkSpecialAtStart(Guid.NewGuid()));
    }

    [Fact]
    public void A_checkout_with_a_special_price_and_no_beneficiary_is_refused()
    {
        var shift = TestWorld.OpenShift();
        var product = TestWorld.Sellable("كولا", 20m, stock: 5);
        Assert.Throws<BusinessRuleValidationException>(() =>
            Sale.CheckoutCash(shift, TestWorld.Staff, "GS-1", new[] { new Sale.ProductLine(product, 1) },
                null, null, null, customerId: null, specialPrice: true));
    }

    [Fact]
    public void A_manual_debt_can_be_corrected_only_while_it_is_open_and_untouched()
    {
        var debt = ManualDebt.Create("أحمد", null, null, 100m, "دين يدوي", TestWorld.Admin);
        var shift = TestWorld.OpenShift(0m);

        debt.Settle(40m, shift.Id, TestWorld.Admin, null, null);
        Assert.Throws<BusinessRuleValidationException>(() => debt.Reverse("خطأ", TestWorld.Admin));

        var untouched = ManualDebt.Create("محمود", null, null, 50m, "دين", TestWorld.Admin);
        untouched.Reverse("مسجل بالخطأ", TestWorld.Admin);
        Assert.Equal(ManualDebtStatus.Reversed, untouched.Status);
        Assert.Throws<BusinessRuleValidationException>(() => untouched.Hide(TestWorld.Admin));
    }

    [Fact]
    public void A_settlement_never_exceeds_what_is_left_and_a_settled_debt_takes_no_more()
    {
        var debt = ManualDebt.Create("أحمد", null, null, 100m, "دين", TestWorld.Admin);
        var shift = TestWorld.OpenShift(0m);

        Assert.Throws<BusinessRuleValidationException>(() => debt.Settle(101m, shift.Id, TestWorld.Admin, null, null));
        Assert.Throws<BusinessRuleValidationException>(() => debt.Settle(0m, shift.Id, TestWorld.Admin, null, null));
        debt.Settle(100m, shift.Id, TestWorld.Admin, null, null);
        Assert.Equal(ManualDebtStatus.Settled, debt.Status);
        Assert.Equal(0m, debt.Remaining);
        Assert.Throws<BusinessRuleValidationException>(() => debt.Settle(1m, shift.Id, TestWorld.Admin, null, null));
    }

    [Fact]
    public void A_manual_debt_needs_a_name_a_positive_amount_and_a_reason()
    {
        Assert.Throws<BusinessRuleValidationException>(() => ManualDebt.Create(" ", null, null, 10m, "سبب", TestWorld.Admin));
        Assert.Throws<BusinessRuleValidationException>(() => ManualDebt.Create("أحمد", null, null, 0m, "سبب", TestWorld.Admin));
        Assert.Throws<BusinessRuleValidationException>(() => ManualDebt.Create("أحمد", null, null, 10.005m, "سبب", TestWorld.Admin));
        Assert.Throws<BusinessRuleValidationException>(() => ManualDebt.Create("أحمد", null, null, 10m, " ", TestWorld.Admin));
        Assert.Throws<BusinessRuleValidationException>(() => ManualDebt.Create("أحمد", null, null, 10m, "سبب", Guid.Empty));
    }

    [Fact]
    public void A_debt_payment_needs_a_shift_and_an_actor()
    {
        var debt = ManualDebt.Create("أحمد", null, null, 100m, "دين", TestWorld.Admin);
        Assert.Throws<BusinessRuleValidationException>(() => debt.Settle(10m, Guid.Empty, TestWorld.Admin, null, null));
        Assert.Throws<BusinessRuleValidationException>(() => debt.Settle(10m, Guid.NewGuid(), Guid.Empty, null, null));
    }

    [Fact]
    public void Only_an_admin_approval_and_a_reason_make_a_discount_valid()
    {
        var withStaffApprover = new Sale.DiscountInput(DiscountType.Percent, 5m, "خصم", Guid.Empty,
            DiscountRules.DefaultMaxProductPercent, DiscountRules.DefaultMaxGamingPercent);
        Assert.Throws<BusinessRuleValidationException>(() =>
            Sale.ComputeDiscountAmount(withStaffApprover, 100m, 100m, 0m));
    }
}
