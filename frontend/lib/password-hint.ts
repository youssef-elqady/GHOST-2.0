// The password rule the system actually enforces, in one place, because the hint under the "add employee" form promised
// something else: 12 characters with a capital letter and a symbol. Nobody ever enforced that.
// The enforced rule lives in GHOST.Infrastructure\Identity: GhostIdentityServiceCollectionExtensions sets
// RequiredLength = 8, RequireDigit = true, and leaves RequireUppercase / RequireLowercase / RequireNonAlphanumeric false,
// and LettersPasswordValidator adds "at least one letter". The owner's rule (2026-12-02) is "at least 8 characters,
// letters and numbers, nothing stricter", so the hint must not ask for anything more.
// frontend\tests\password-hint.test.mts reads the backend settings and fails if this text drifts from them.
export const PASSWORD_MIN_LENGTH = 8
export const PASSWORD_MAX_LENGTH = 128
export const PASSWORD_HINT =
  '8 أحرف على الأقل، وفيها حرف ورقم على الأقل. الحروف الكبيرة والرموز غير مطلوبة. يُطلب من الموظف تغييرها عند أول دخول.'
