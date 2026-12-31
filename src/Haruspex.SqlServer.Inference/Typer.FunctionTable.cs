using System.Collections.Frozen;
using System.Collections.Immutable;
using System.Globalization;
using Haruspex.Ir;
using Haruspex.SqlServer.Semantics;
using Microsoft.SqlServer.TransactSql.ScriptDom;
using static Haruspex.Ir.IrNullRule;
using F = Haruspex.SqlServer.Semantics.BuiltInFunctions;

namespace Haruspex.SqlServer.Inference;

// The function table: a row for each built-in function of the catalogue (BuiltInFunctions), saying how inference types a call
// of it, and the one path a call is typed by (Function, below). A function the catalogue lacks is not modelled. The typing methods are
// the typer's own methods, which is why the table is a part of it; docs/built-in-functions.md, README.md in this folder ("Window
// functions") and the guide's chapter docs/internals/08-the-sql-server-type-system-as-data.md explain the rules.
internal sealed partial class Typer
{
    private const string DateKinds = "Date_functions_are_typed_by_their_kind_and_dateadd_by_its_dates_type";

    private const string DateIntegers = "A_date_function_given_an_integer_converts_it_and_any_date_beside_it_to_datetime_which_may_overflow";

    private const string DateNulls = "A_date_function_is_null_when_an_argument_is_but_eomonth_ignores_a_null_offset";

    private const string Rounded = "Datetrunc_and_date_bucket_keep_the_dates_type_and_are_null_only_for_a_null_date_or_width";

    private const string Offsets = "Switchoffset_and_todatetimeoffset_are_datetimeoffset_of_the_dates_fractional_digits";

    private const string Now = "The_current_date_and_time_functions_are_never_null";

    private const string Trims = "Trimming_and_case_keep_the_strings_length_and_make_a_fixed_length_string_varying";

    private const string CutByCharacters = "Each_function_that_counts_characters_allows_for_the_widest_of_the_collation";

    private const string Parts = "Left_right_and_substring_are_as_long_as_a_literal_length_allows";

    private const string Lengths = "Len_and_datalength_are_int_or_bigint_over_max_and_len_ignores_trailing_spaces";

    private const string Escapes = "String_escape_is_nvarchar_max_and_formatmessage_nvarchar_4000_writing_a_null_argument_as_null_in_brackets";

    private const string Codes = "Ascii_and_unicode_are_int_and_null_for_an_empty_string";

    private const string Positions = "Charindex_and_patindex_are_int_or_bigint_over_max_and_null_only_for_a_null_argument";

    private const string WideStarts = "A_start_or_length_past_int_overflows_in_charindex_substring_left_and_right_and_one_not_a_number_is_refused";

    private const string Counts = "Replicate_and_space_are_as_long_as_a_literal_count_allows_up_to_8000_bytes_and_null_for_a_negative_one";

    private const string Fixed = "Translate_is_8000_bytes_unless_its_string_is_max_and_soundex_and_difference_are_fixed";

    private const string Rounding = "Round_floor_ceiling_abs_and_sign_are_typed_by_their_argument";

    private const string RoundingOverflow = "Floor_ceiling_abs_and_sign_overflow_only_where_the_type_cannot_hold_the_result";

    private const string Floats = "Power_is_typed_by_its_first_argument_and_the_others_are_float";

    private const string LostPrecision = "Each_function_that_converts_a_decimal_or_averages_one_is_null_when_it_rounds_under_both_others_off";

    private const string LostPrecisionUnderTry = "Under_try_cast_a_loss_of_precision_is_null_whenever_numeric_roundabort_is_on";

    private const string Domains = "A_math_function_outside_its_domain_is_an_error_by_default_and_null_under_the_callers_options";

    private const string Trigonometry = "The_trigonometric_functions_and_pi_are_float_and_null_only_outside_their_domain_under_the_callers_options";

    private const string Angles = "Degrees_and_radians_keep_an_integers_type_or_a_floats_and_degrees_may_overflow";
    private const string DecimalAngles = "Degrees_and_radians_of_a_decimal_widen_it_to_38_digits_and_of_money_give_money_and_either_may_overflow";

    private const string Extremes = "Greatest_and_least_skip_nulls_and_cap_a_max_string_at_8000_bytes_which_a_longer_value_fails";

    private const string Tests = "Isjson_is_an_int_null_for_null_and_newid_a_uniqueidentifier_never_null";

    private const string Digested = "Hashbytes_is_varbinary_8000_of_its_algorithms_length_and_null_for_an_algorithm_it_does_not_run";

    private const string Compressed = "Compress_and_decompress_are_varbinary_max_null_only_for_null_and_decompress_of_other_bytes_is_an_error";

    private const string ZeroOrOne = "Isdate_and_isjson_give_0_or_1_and_isjson_null_for_null";

    private const string Expressions = "The_regular_expression_functions_but_regexp_like_are_there_at_every_compatibility_level_and_refuse_what_they_cannot_read";

    private const string Matches = "Regexp_instr_and_regexp_count_are_int_from_0_and_null_only_for_a_null_argument";

    private const string Formatted = "Format_is_nvarchar_4000_of_a_number_or_a_date_and_null_for_a_null_value_or_a_format_it_cannot_apply";

    private const string Checksums = "Checksum_and_binary_checksum_are_int_never_null_even_over_only_nulls";

    private const string Levels = "Format_rand_checksum_binary_checksum_and_isnumeric_are_there_at_every_compatibility_level";

    private const string PathLevels = "Json_path_exists_json_modify_and_unistr_are_there_at_every_compatibility_level";

    private const string Fuzzy = "The_fuzzy_matching_functions_are_int_but_jaro_winkler_distance_a_float_and_null_only_for_a_null_argument";

    private const string FuzzyRanges = "The_fuzzy_matching_functions_stay_within_their_ranges_over_strings_at_their_edges";

    private const string FuzzyRefusals = "The_fuzzy_matching_functions_refuse_max_strings_of_two_kinds_other_types_and_a_sql_collation";

    private const string BitsKept = "The_bit_functions_keep_their_values_type_and_are_null_only_for_a_null_argument";

    private const string BitRefusals = "The_bit_functions_refuse_what_they_cannot_read_and_fail_outside_a_values_bits";

    private const string StillFails = "A_bit_or_base64_call_that_fails_is_an_error_in_a_conversion_a_null_test_and_a_taken_branch";

    private const string BitLevels = "The_bit_base64_and_collation_functions_are_there_at_every_compatibility_level";

    private const string Products = "Product_is_typed_by_its_argument_and_a_decimal_with_places_has_6";

    private const string ProductNulls = "Product_past_its_type_is_null_or_a_wrong_value_by_the_order_of_its_rows";

    private const string ProductRefusals = "Product_and_the_approximate_percentiles_refuse_what_they_cannot_read";

    private const string Approximate = "The_approximate_percentiles_are_float_or_their_argument_and_null_over_no_values";

    private const string LevelTableObserved = "Each_construct_the_level_table_names_is_refused_below_its_level_and_taken_from_it";

    /// <summary>Below 110 SQL Server refuses it as it compiles the statement: 195 for an unknown function name, 10762 for a percentile.</summary>
    private static readonly LevelNeeded From110 = new(110, "195", WhenRun: false);

    private static readonly LevelNeeded PercentileFrom110 = new(110, "10762", WhenRun: false);

    /// <summary>A rowset function whose name SQL Server doesn't find below the level (208), so the call fails when it runs.</summary>
    private static LevelNeeded FoundFrom(BuiltInFunction function) => new(RowsetFunctions.LevelOf(function) ?? 100, "208", WhenRun: true);

    private const string ApproximateLevels = "Product_is_there_at_every_compatibility_level_and_the_approximate_percentiles_from_110";

    private const string ApproximateOnce = "The_approximate_percentiles_differ_between_computations_and_a_query_computes_each_once";

    private const string ApproximateGroups = "An_approximate_percentile_of_a_rollup_cube_or_grouping_set_may_be_another_groups_value";

    private const string Places = "Cume_dist_and_percent_rank_are_floats_from_0_to_1_and_never_null";

    private const string PlaceRefusals = "Cume_dist_and_percent_rank_refuse_an_argument_a_frame_and_a_window_without_order";

    private const string Parsing = "Parse_is_the_target_type_and_null_only_for_null_text_and_try_parse_also_for_text_it_cannot_read";

    private const string ParsedRefusals = "Parse_and_try_parse_refuse_other_targets_and_anything_but_characters";

    private const string ParsedCultures = "A_null_culture_is_an_error_for_parse_and_try_parse_never_null";

    private const string TimeZones = "The_servers_time_zone_is_nvarchar_128_and_no_null_was_seen_on_linux";

    private const string FuzzyLevels = "The_fuzzy_matching_functions_need_no_preview_features_and_are_there_at_every_compatibility_level";

    private const string FuzzyMaximum = "Edit_distance_past_a_maximum_from_0_is_one_more_than_it_and_a_negative_one_is_ignored";

    private const string FuzzyLength = "Edit_distance_is_never_more_than_the_longer_declared_length_of_its_strings";

    private const string PermissionColumns = "The_permission_rowsets_have_fixed_columns_whatever_the_level_or_the_databases_collation";

    private const string MyPermissions = "Fn_my_permissions_is_never_null_for_any_class_securable_or_caller";

    private const string BuiltinPermissions = "Fn_builtin_permissions_is_never_null_for_any_class";

    private const string BareRowsets = "A_bare_fn_name_is_the_system_rowset_whatever_the_project_defines";

    private const string RowsetLevels = "The_security_rowsets_are_there_at_every_compatibility_level_and_the_colon_form_at_none";

    private const string RegexpTables = "Regexp_matches_and_regexp_split_to_table_have_fixed_columns_never_null_and_no_rows_for_a_null_argument";

    private const string RegexpTableNumbers = "Regexp_matches_and_regexp_split_to_table_number_their_rows_from_1_within_each_call";

    private const string RegexpTableRefusals = "Regexp_matches_and_regexp_split_to_table_refuse_what_the_scalar_functions_refuse";

    private const string RegexpTableLevels = "Regexp_matches_and_regexp_split_to_table_need_compatibility_level_170";

    private const string Choices = "Case_iif_and_choose_take_the_type_of_highest_precedence_over_their_results";

    private const string Coalescing = "Coalesce_takes_the_type_of_highest_precedence_and_isnull_the_first_arguments";

    private const string Windowed = "Window_functions_are_typed_by_their_kind_or_their_argument";

    private const string Ranking = "Ranking_is_never_null_and_percentiles_are_null_only_over_all_null_input";

    private const string Frames = "A_frame_that_may_leave_out_the_current_row_can_be_empty_and_give_null_over_a_never_null_column";

    private const string Respected = "Respect_nulls_is_the_call_without_it_and_ignore_nulls_keeps_the_arguments_type_and_collation";

    private const string FirstIgnoringNulls = "First_and_last_value_ignoring_nulls_are_null_only_when_every_value_the_frame_reaches_is_or_it_is_empty";

    private const string RowsIgnoringNulls = "Lag_and_lead_ignoring_nulls_count_the_offset_in_rows_not_in_values";

    private const string EdgeIgnoringNulls = "Lag_and_lead_ignoring_nulls_give_the_default_only_past_the_partitions_edge_and_null_after_rows_of_nulls";

    private const string OffsetZeroIgnoringNulls = "Lag_and_lead_ignoring_nulls_at_offset_0_read_on_from_a_null_row_and_never_give_the_default";

    private const string Statistics = "The_statistical_aggregates_are_float_and_the_sample_forms_null_over_fewer_than_two_values";

    private const string OneRow = "An_aggregate_without_group_by_returns_exactly_one_row_even_over_no_rows";

    private const string Refusals = "Json_value_eomonth_string_agg_and_percentiles_refuse_arguments_they_cannot_read";

    private const string Counters = "Rowcount_trancount_and_error_are_int_rowcount_big_a_bigint_and_none_is_ever_null";

    private const string Identities = "Scope_identity_and_the_last_identity_are_numeric_38_0_and_null_after_an_insert_into_a_table_without_one";

    private const string Errors = "Error_functions_are_null_outside_a_catch_and_error_procedure_inside_one_for_an_error_outside_a_module";

    private const string OutsideCatch = "NULL outside a CATCH";

    private const string NeverNull = "The_session_and_server_values_are_never_null_in_a_batch_a_module_a_trigger_dynamic_sql_a_transaction_or_activation";

    private const string Restarted = "A_startup_procedure_gets_every_value_and_servername_is_null_on_a_server_with_no_local_name";

    private const string ServerCounts = "The_servers_counters_are_int_with_a_value_wherever_they_are_read_and_past_an_int_were_not_observed";

    private const string StorageLevels = "Partition_and_the_text_pointers_are_there_at_every_compatibility_level";

    private const string NoNames = "App_name_and_host_name_are_nvarchar_128_and_empty_not_null_for_a_client_that_sends_neither";

    private const string Logins = "The_login_functions_are_nvarchar_int_or_varbinary_and_null_for_a_user_without_a_login_or_a_login_that_is_missing";

    // The login functions are left unknown until a Windows server is observed (decision 0173): a login known only through a
    // Windows group is the state most likely to make one NULL, and it can't be made on Linux.
    private const string LoginNotObserved = "a login through a Windows group may make it NULL, and no Windows server has been observed, so it is not modelled.";

    private const string Variants = "Session_context_connectionproperty_and_sessionproperty_are_sql_variant";

    private const string NcharKinds = "Nchar_is_nchar_1_or_nvarchar_2_under_a_supplementary_character_collation_and_null_outside_its_range";

    private const string NcharCodes = "Nchar_converts_its_code_to_int_so_a_bigint_past_it_overflows_and_a_decimal_is_cut";

    private const string Fetches = "Fetch_status_and_cursor_rows_are_int_and_never_null_before_any_cursor_and_through_a_cursors_life";

    private const string Triggered = "Trigger_nestlevel_is_int_and_null_only_for_a_null_argument_in_and_out_of_a_trigger";

    private const string OutsideTrigger = "Columns_updated_is_varbinary_4000_and_null_outside_a_dml_trigger_even_in_a_procedure_one_runs";

    private const string IdentityProperties = "Ident_seed_and_ident_incr_are_numeric_38_0_and_null_for_a_table_without_an_identity_a_missing_one_or_one_the_caller_cannot_see";

    private const string Lookups = "A_lookup_by_name_or_id_is_null_for_one_that_names_nothing_and_for_a_null_argument";

    private const string Hidden = "A_lookup_is_null_for_an_object_the_caller_cannot_see";

    private const string WideIds = "An_id_given_to_a_lookup_is_converted_to_int_or_smallint_and_may_overflow";

    private const string CatalogueTypes = "The_catalogue_functions_are_typed_as_the_server_describes_them_and_four_property_functions_are_sql_variant";

    private const string CatalogueLevels = "The_catalogue_functions_are_there_at_every_compatibility_level";

    private const string Properties = "The_property_functions_of_int_are_null_for_a_property_they_do_not_know_or_that_does_not_apply";

    private const string DefaultSchema = "Schema_id_and_schema_name_without_an_argument_are_null_for_a_user_whose_default_schema_does_not_exist";

    private const string AppLocks = "Applock_mode_and_applock_test_are_never_null_and_an_error_for_an_argument_they_cannot_use";

    private const string NoDefaultSchema = "NULL for a user whose default schema does not exist";

    private const string DefinitionHidden = "NULL for a table, an encrypted module, and a module the caller can't see";

    // Full-text search is not on the test server; a property function of it is left unknown until a server with it is observed.
    private const string FullTextNotObserved = "it has not been observed on a server with full-text search, so it is not modelled.";

    private const string SecurityTypes = "The_security_functions_are_typed_as_the_server_describes_them_and_loginproperty_is_sql_variant";

    private const string SecurityLevels = "The_security_functions_are_there_at_every_compatibility_level";

    private const string Checks = "A_membership_or_permission_check_is_null_for_a_name_that_resolves_to_nothing_and_for_a_null_argument";

    private const string ChecksHidden = "A_membership_or_permission_check_is_null_for_what_the_caller_cannot_see";

    private const string BareNull = "A_bare_null_where_a_lookup_or_a_check_reads_a_name_is_a_null_name";

    private const string OtherAggregates = "Checksum_agg_grouping_id_and_approx_count_distinct_are_aggregates_that_make_one_row";

    private const string VectorNulls = "The_vector_functions_are_null_only_for_a_null_argument";

    private const string VectorSums = "Vector_distance_and_vector_norm_are_float_and_overflow_past_real_only_where_they_sum";

    private const string VectorRefusals = "The_vector_functions_refuse_what_is_not_a_vector_vectors_of_two_dimensions_and_a_metric_they_do_not_know";

    private const string VectorLevels = "The_vector_functions_are_there_at_every_compatibility_level";

    private const string IdReads = "The_functions_that_read_an_id_are_null_for_text_that_is_no_id_of_an_existing_table_of_their_kind";

    private const string IdReadRefusals = "The_functions_that_read_an_id_refuse_an_integer_and_a_max_string";

    private const string IdBuilds = "The_functions_that_build_an_id_are_null_for_an_object_that_is_no_table_of_their_kind";

    private const string IdBuildRefusals = "The_functions_that_build_an_id_take_integers_only";

    private const string CryptoTypes = "The_cryptographic_functions_are_typed_as_the_server_describes_them_whatever_their_arguments";

    private const string CryptoLevels = "The_cryptographic_functions_are_there_at_every_compatibility_level";

    private const string CryptoRefusals = "The_cryptographic_functions_refuse_a_bare_null_and_an_argument_of_a_type_they_do_not_read";

    private const string KeyNotOpen = "A_symmetric_key_encryption_or_decryption_is_null_when_the_key_is_not_open_in_the_session";

    private const string NotFitting = "A_decryption_is_null_for_bytes_its_key_passphrase_password_or_authenticator_does_not_fit";

    private const string TooLong = "An_encryption_is_null_for_a_text_whose_ciphertext_would_pass_8000_bytes_and_an_error_for_a_longer_max_text";

    private const string KeyLookups = "A_key_or_certificate_function_is_null_for_a_name_or_id_that_resolves_to_nothing_and_for_a_null_argument";

    private const string KeysHidden = "A_key_or_certificate_function_is_null_for_what_the_caller_cannot_see";

    private const string Signing = "Signing_is_null_for_a_key_that_resolves_to_nothing_a_password_that_does_not_fit_or_a_null_text";

    private const string Verifying = "Verifying_a_signature_is_null_only_for_a_null_key_id_and_0_for_one_that_resolves_to_nothing";

    private const string OtherKeyAt160 = "At_level_160_a_decryption_by_another_certificate_or_asymmetric_key_may_give_bytes_and_at_170_gives_null";

    private const string NoKey = "NULL for a key name that resolves to nothing the caller can see";

    private const string NoCertificate = "NULL for a certificate id that resolves to nothing the caller can see";

    private const string KeyClosed = "NULL when the symmetric key isn't open in the session";

    private const string BytesNotFitting = "NULL for bytes that aren't the key's ciphertext, or an authenticator that doesn't fit them";

    private const string PasswordNotFitting = "NULL for a protected private key whose password is missing or wrong";

    private const string AsymmetricPasswordMissing = "NULL for a protected private key whose password is missing (a wrong one is an error, 15466)";

    private const string TextTooLong = "NULL for a text whose ciphertext would pass 8,000 bytes";

    private static readonly ScalarType Cipher = new(BuiltInType.VarBinary, BuiltInType.MostBytes);

    private static FunctionTyping Typing(
        BuiltInFunction function, (int, int?)? arity, string rule, IrNullRule[] nulls, string[] observedIn,
        Func<Typer, ScalarExpression, ReadScope, Value>? type, bool readsOnlyItsArguments = true, OtherForms otherForms = OtherForms.FormNotModelled, Clause reads = Clause.None, LevelNeeded? needs = null) =>
        new(function, arity, otherForms, rule, [.. nulls], [.. needs is null ? observedIn : [.. observedIn, LevelTableObserved]], reads, readsOnlyItsArguments, type, needs);

    /// <summary>The row of a function a call of which gives one value throughout a statement (<see cref="FunctionTyping.OnceAStatement"/>), with the test that observed it.</summary>
    private static FunctionTyping OnceAStatement(FunctionTyping row) => row with
    {
        OnceAStatement = true,
        ObservedIn = [.. row.ObservedIn, "A_function_that_gives_one_value_throughout_a_statement_held_in_a_list_that_reads_no_table"],
    };

    private static FunctionCall Call(ScalarExpression call) => (FunctionCall)call;

    private static FunctionTyping WindowRow(BuiltInFunction function, (int, int?) arity, string rule, IrNullRule[] nulls, string[] observedIn, WindowRule window, Clause reads = Clause.None, LevelNeeded? needs = null) =>
        Typing(function, arity, rule, nulls, observedIn, (a, e, s) => a.Window(Call(e), s, function, window), readsOnlyItsArguments: false, OtherForms.WindowNotModelled, Clause.Over | reads, needs);

    private static FunctionTyping AggregateRow(BuiltInFunction function, (int, int?)? arity, string rule, IrNullRule[] nulls, string[] observedIn, Func<Typer, ScalarExpression, ReadScope, Value> type, Clause reads = Clause.None, LevelNeeded? needs = null) =>
        Typing(function, arity, rule, nulls, observedIn, type, readsOnlyItsArguments: true, OtherForms.AggregateNotModelled, reads, needs);

    /// <summary>Every row, one for each function of the catalogue.</summary>
    internal static ImmutableArray<FunctionTyping> FunctionTable { get; } =
    [
        // ---- dates ----
        Typing(ScalarFunctions.DateDiff, (3, 3), "int", [ArithmeticOverflow], [DateIntegers, DateKinds, DateNulls], (a, e, s) => a.DateDiff(Call(e), ScalarType.Of(BuiltInType.Int), s)),
        Typing(ScalarFunctions.DateDiffBig, (3, 3), "bigint", [ArithmeticOverflow], [DateIntegers, DateKinds, DateNulls], (a, e, s) => a.DateDiff(Call(e), ScalarType.Of(BuiltInType.BigInt), s)),
        Typing(ScalarFunctions.DateAdd, (3, 3), "the date's type, datetime for a string or an integer", [ArithmeticOverflow], [DateIntegers, DateKinds, DateNulls], (a, e, s) => a.DateAdd(Call(e), s)),
        Typing(ScalarFunctions.DatePart, (2, 2), "int", [ArithmeticOverflow], [DateIntegers, DateKinds, DateNulls], (a, e, s) => a.DatePart(Call(e), Call(e).Parameters[1], ScalarType.Of(BuiltInType.Int), s)),
        Typing(ScalarFunctions.Year, (1, 1), "int", [ArithmeticOverflow], [DateIntegers, DateKinds, DateNulls], (a, e, s) => a.DatePart(Call(e), Call(e).Parameters[0], ScalarType.Of(BuiltInType.Int), s)),
        Typing(ScalarFunctions.Month, (1, 1), "int", [ArithmeticOverflow], [DateIntegers, DateKinds], (a, e, s) => a.DatePart(Call(e), Call(e).Parameters[0], ScalarType.Of(BuiltInType.Int), s)),
        Typing(ScalarFunctions.Day, (1, 1), "int", [ArithmeticOverflow], [DateIntegers, DateKinds], (a, e, s) => a.DatePart(Call(e), Call(e).Parameters[0], ScalarType.Of(BuiltInType.Int), s)),
        Typing(ScalarFunctions.DateName, (2, 2), "nvarchar(30)", [ArithmeticOverflow], [DateIntegers, DateKinds, DateNulls], (a, e, s) => a.DatePart(Call(e), Call(e).Parameters[1], new ScalarType(BuiltInType.NVarChar, 30), s)),
        Typing(ScalarFunctions.EndOfMonth, (1, 2), "date", [], [DateKinds, DateNulls, Refusals], (a, e, s) => a.EndOfMonth(Call(e), s)),
        Typing(ScalarFunctions.DateFromParts, (3, 3), "date", [], [DateKinds, DateNulls], (a, e, s) => a.FromParts(Call(e), ScalarType.Of(BuiltInType.Date), s)),
        Typing(ScalarFunctions.DateTimeFromParts, (7, 7), "datetime", [], [DateKinds, DateNulls], (a, e, s) => a.FromParts(Call(e), ScalarType.Of(BuiltInType.DateTime), s)),
        Typing(ScalarFunctions.SmallDateTimeFromParts, (5, 5), "smalldatetime", [], [DateKinds], (a, e, s) => a.FromParts(Call(e), ScalarType.Of(BuiltInType.SmallDateTime), s)),
        Typing(ScalarFunctions.DateTime2FromParts, (8, 8), "datetime2 of the precision given", [], [DateKinds, DateNulls], (a, e, s) => a.FromParts(Call(e), ScalarType.Of(BuiltInType.DateTime2), s, precision: true)),
        Typing(ScalarFunctions.TimeFromParts, (5, 5), "time of the precision given", [], [DateKinds, DateNulls], (a, e, s) => a.FromParts(Call(e), ScalarType.Of(BuiltInType.Time), s, precision: true)),
        Typing(ScalarFunctions.DateTimeOffsetFromParts, (10, 10), "datetimeoffset of the precision given", [], [DateKinds], (a, e, s) => a.FromParts(Call(e), ScalarType.Of(BuiltInType.DateTimeOffset), s, precision: true)),
        Typing(ScalarFunctions.DateTruncate, (2, 2), "the date's type", [], [Rounded], (a, e, s) => a.DateRounded(Call(e), s, bucket: false)),
        Typing(ScalarFunctions.DateBucket, (3, 4), "the date's type", [ArithmeticOverflow], [Rounded], (a, e, s) => a.DateRounded(Call(e), s, bucket: true)),
        Typing(ScalarFunctions.SwitchOffset, (2, 2), "datetimeoffset of the date's fractional digits", [ArithmeticOverflow], [Offsets], (a, e, s) => a.AtOffset(Call(e), s)),
        Typing(ScalarFunctions.ToDateTimeOffset, (2, 2), "datetimeoffset of the date's fractional digits", [ArithmeticOverflow], [Offsets], (a, e, s) => a.AtOffset(Call(e), s)),
        Typing(ScalarFunctions.AtTimeZone, null, "datetimeoffset of the date's fractional digits", [], ["At_time_zone_is_datetimeoffset_of_the_dates_fractional_digits_and_null_only_for_a_null_date_or_zone"], (a, e, s) => e is AtTimeZoneCall call ? a.AtTimeZone(call, s) : a.NotModelled(e, "no function of this name can be called.")),
        Typing(ScalarFunctions.IsDate, (1, 1), "int, 0 or 1, never null", [], ["Isdate_is_an_int_never_null", ZeroOrOne], (a, e, s) => Within(a.IsDate(Call(e), s), 0, 1, "ISDATE")),
        OnceAStatement(Typing(ScalarFunctions.GetDate, (0, 0), "datetime, never null", [], [Now], (a, e, s) => a.Typed(ScalarType.Of(BuiltInType.DateTime), [], e), readsOnlyItsArguments: false)),
        OnceAStatement(Typing(ScalarFunctions.GetUtcDate, (0, 0), "datetime, never null", [], [Now], (a, e, s) => a.Typed(ScalarType.Of(BuiltInType.DateTime), [], e), readsOnlyItsArguments: false)),
        OnceAStatement(Typing(ScalarFunctions.SysDateTime, (0, 0), "datetime2(7), never null", [], [Now], (a, e, s) => a.Typed(new ScalarType(BuiltInType.DateTime2, Precision: 7), [], e), readsOnlyItsArguments: false)),
        OnceAStatement(Typing(ScalarFunctions.SysUtcDateTime, (0, 0), "datetime2(7), never null", [], [Now], (a, e, s) => a.Typed(new ScalarType(BuiltInType.DateTime2, Precision: 7), [], e), readsOnlyItsArguments: false)),
        OnceAStatement(Typing(ScalarFunctions.SysDateTimeOffset, (0, 0), "datetimeoffset(7), never null", [], [Now], (a, e, s) => a.Typed(new ScalarType(BuiltInType.DateTimeOffset, Precision: 7), [], e), readsOnlyItsArguments: false)),
        OnceAStatement(Typing(ScalarFunctions.CurrentTimestamp, null, "datetime, never null", [], [Now], (a, e, s) => a.Typed(ScalarType.Of(BuiltInType.DateTime), [], e), readsOnlyItsArguments: false)),
        OnceAStatement(Typing(ScalarFunctions.CurrentDate, null, "date, never null", [], [Now], (a, e, s) => a.Typed(ScalarType.Of(BuiltInType.Date), [], e), readsOnlyItsArguments: false)),

        // ---- strings ----
        Typing(ScalarFunctions.LTrim, (1, 2), "the string's length, varying", [], [Trims], (a, e, s) => a.Trim(Call(e), Call(e).Parameters[0], Call(e).Parameters.Count == 2 ? Call(e).Parameters[1] : null, s)),
        Typing(ScalarFunctions.RTrim, (1, 2), "the string's length, varying", [], [Trims], (a, e, s) => a.Trim(Call(e), Call(e).Parameters[0], Call(e).Parameters.Count == 2 ? Call(e).Parameters[1] : null, s)),

        // TRIM(chars FROM s) is given as (chars, s).
        Typing(ScalarFunctions.Trim, (1, 2), "the string's length, varying", [], [Trims, "Trim_from_one_side_keeps_the_strings_type_and_when_it_is_null"], (a, e, s) => Call(e).Parameters.Count == 2 ? a.Trim(Call(e), Call(e).Parameters[1], Call(e).Parameters[0], s) : a.Trim(Call(e), Call(e).Parameters[0], null, s), reads: Clause.TrimSide),
        Typing(ScalarFunctions.Upper, (1, 1), "varying, as long as the string, or for varchar as its collation's widest characters may make it", [], [Trims, CutByCharacters], (a, e, s) => a.Cased(Call(e), s)),
        Typing(ScalarFunctions.Lower, (1, 1), "varying, as long as the string, or for varchar as its collation's widest characters may make it", [], [Trims, CutByCharacters], (a, e, s) => a.Cased(Call(e), s)),
        Typing(ScalarFunctions.Substring, (3, 3), "the string varying, as long as a literal length in its collation's widest characters allows", [ArithmeticOverflow], [Parts, CutByCharacters, WideStarts], (a, e, s) => a.Part(e, Call(e).Parameters[0], [Call(e).Parameters[1], Call(e).Parameters[2]], Call(e).Parameters[2], s)),
        Typing(ScalarFunctions.Left, (2, 2), "the string varying, as long as a literal length in its collation's widest characters allows", [ArithmeticOverflow], [Parts, CutByCharacters, WideStarts], (a, e, s) => a.Part(e, ((LeftFunctionCall)e).Parameters[0], [((LeftFunctionCall)e).Parameters[1]], ((LeftFunctionCall)e).Parameters[1], s), otherForms: OtherForms.ExpressionNotModelled),
        Typing(ScalarFunctions.Right, (2, 2), "the string varying, as long as a literal length in its collation's widest characters allows", [ArithmeticOverflow], [Parts, CutByCharacters, WideStarts], (a, e, s) => a.Part(e, ((RightFunctionCall)e).Parameters[0], [((RightFunctionCall)e).Parameters[1]], ((RightFunctionCall)e).Parameters[1], s), otherForms: OtherForms.ExpressionNotModelled),
        Typing(ScalarFunctions.Len, (1, 1), "int, bigint over max", [], [Lengths], (a, e, s) => a.Length(Call(e), Call(e).Parameters[0], s, bytes: false)),
        Typing(ScalarFunctions.DataLength, (1, 1), "int, bigint over max", [], [Lengths], (a, e, s) => a.Length(Call(e), Call(e).Parameters[0], s, bytes: true)),
        Typing(ScalarFunctions.Replace, (3, 3), "varchar(8000) or nvarchar(4000), max when the string is", [], ["Replace_widens_to_8000_bytes_unless_its_string_is_max"], (a, e, s) => a.Replace(Call(e), s)),
        Typing(ScalarFunctions.StringEscape, (2, 2), "nvarchar(max)", [], [Escapes], (a, e, s) => a.StringEscape(Call(e), s)),
        Typing(ScalarFunctions.FormatMessage, (1, null), "nvarchar(4000)", [], [Escapes], (a, e, s) => a.FormatMessage(Call(e), s)),
        Typing(ScalarFunctions.Concat, null, "as long as its arguments together, never null", [], ["Concat_is_as_long_as_its_arguments_together_up_to_8000_bytes_and_never_null"], (a, e, s) => a.Concat(Call(e), s, separated: false)),
        Typing(ScalarFunctions.ConcatWithSeparator, null, "as long as its arguments and separators together, never null", [], ["Concat_is_as_long_as_its_arguments_together_up_to_8000_bytes_and_never_null"], (a, e, s) => a.Concat(Call(e), s, separated: true)),

        Typing(ScalarFunctions.Ascii, (1, 1), "int, 0 to 255", [OutOfRange], [Codes, "Ascii_is_a_byte_from_0_to_255_whatever_the_character_or_collation"], (a, e, s) => Within(a.FirstCode(Call(e), s), 0, 255, "ASCII")),
        Typing(ScalarFunctions.Unicode, (1, 1), "int", [OutOfRange], [Codes], (a, e, s) => a.FirstCode(Call(e), s)),
        Typing(ScalarFunctions.CharOf, (1, 1), "char(1)", [OutOfRange, ArithmeticOverflow], ["Char_is_char_1_and_null_outside_0_to_255_and_overflows_past_int"], (a, e, s) => a.CharOf(Call(e), s)),
        Typing(ScalarFunctions.NcharOf, (1, 1), "nchar(1), or nvarchar(2) under a database's supplementary-character collation; not modelled where the collation isn't known", [OutOfRange, ArithmeticOverflow], [NcharKinds, NcharCodes], (a, e, s) => a.NcharOf(Call(e), s)),
        Typing(ScalarFunctions.CharIndex, (2, 3), "int, bigint over max", [ArithmeticOverflow], [Positions, WideStarts], (a, e, s) => a.Position(Call(e), s)),
        Typing(ScalarFunctions.PatIndex, (2, 2), "int, bigint over max", [], [Positions], (a, e, s) => a.Position(Call(e), s)),
        Typing(ScalarFunctions.Replicate, (2, 2), "the string varying, as long as a literal count allows up to 8000 bytes", [OutOfRange], [Counts], (a, e, s) => a.Replicate(Call(e), s)),
        Typing(ScalarFunctions.Space, (1, 1), "varchar of a literal count up to 8000, or 8000", [OutOfRange], [Counts], (a, e, s) => a.Space(Call(e), s)),
        Typing(ScalarFunctions.Reverse, (1, 1), "the string's length, varying", [], ["Reverse_keeps_the_strings_length_and_makes_it_varying"], (a, e, s) => a.Trim(Call(e), Call(e).Parameters[0], null, s)),
        Typing(ScalarFunctions.Stuff, (4, 4), "varying, as long as both strings less a literal length, or 8000 bytes", [OutOfRange], ["Stuff_is_as_long_as_its_strings_less_a_literal_length_and_null_for_a_start_or_length_it_cannot_use", CutByCharacters], (a, e, s) => a.Stuff(Call(e), s)),
        Typing(ScalarFunctions.QuoteName, (1, 2), "nvarchar(258)", [OutOfRange], ["Quotename_is_nvarchar_258_and_null_past_128_characters_or_for_a_quote_it_cannot_use"], (a, e, s) => a.QuoteName(Call(e), s)),
        Typing(ScalarFunctions.Str, (1, 3), "varchar(10), or of a literal length, or 8000", [OutOfRange], ["Str_is_varchar_of_its_literal_length_10_by_default_and_null_for_a_length_it_cannot_use"], (a, e, s) => a.Str(Call(e), s)),
        Typing(ScalarFunctions.Translate, (3, 3), "varchar(8000) or nvarchar(4000), max when the string is", [], [Fixed], (a, e, s) => a.Translate(Call(e), s)),
        Typing(ScalarFunctions.Soundex, (1, 1), "varchar(5)", [], [Fixed], (a, e, s) => a.Phonetic(Call(e), new ScalarType(BuiltInType.VarChar, 5), s)),
        Typing(ScalarFunctions.Difference, (2, 2), "int", [], [Fixed], (a, e, s) => a.Phonetic(Call(e), ScalarType.Of(BuiltInType.Int), s)),

        // ---- binary values ----
        Typing(ScalarFunctions.HashBytes, (2, 2), "varbinary(8000), exactly as long as a literal algorithm's digest", [OutOfRange], [Digested], (a, e, s) => a.HashBytes(Call(e), s)),
        Typing(ScalarFunctions.Compress, (1, 1), "varbinary(max)", [], [Compressed], (a, e, s) => a.Compression(Call(e), s, decompress: false)),
        Typing(ScalarFunctions.Decompress, (1, 1), "varbinary(max)", [], [Compressed], (a, e, s) => a.Compression(Call(e), s, decompress: true)),

        // ---- numbers ----
        Typing(ScalarFunctions.Round, (2, 3), "the argument's type, widened", [ArithmeticOverflow], [Rounding, "Round_overflows_when_it_carries_into_a_digit_its_type_lacks_unless_it_truncates"], (a, e, s) => a.Numeric(Call(e), s, a.Round, onlyTheSecondCounts: true)),
        Typing(ScalarFunctions.Floor, (1, 1), "the argument's type, widened, a decimal of no places", [ArithmeticOverflow], [Rounding, RoundingOverflow], (a, e, s) => a.Numeric(Call(e), s, a.FloorOrCeiling)),
        Typing(ScalarFunctions.Ceiling, (1, 1), "the argument's type, widened, a decimal of no places", [ArithmeticOverflow], [Rounding, RoundingOverflow], (a, e, s) => a.Numeric(Call(e), s, a.FloorOrCeiling)),
        Typing(ScalarFunctions.Abs, (1, 1), "the argument's type, widened", [ArithmeticOverflow], [Rounding, RoundingOverflow], (a, e, s) => a.Numeric(Call(e), s, a.Abs)),
        Typing(ScalarFunctions.Sign, (1, 1), "the argument's type, widened", [IrNullRule.PrecisionLoss], [Rounding, RoundingOverflow, "Sign_of_a_decimal_of_38_places_rounds_it_below_level_130"], (a, e, s) => a.Numeric(Call(e), s, a.Sign)),
        Typing(ScalarFunctions.Power, (2, 2), "the first argument's type, a decimal of 38 digits", [ArithmeticOverflow, DomainError], [Floats, "Power_computes_in_float_and_overflows_or_divides_by_zero_as_its_type_allows"], (a, e, s) => a.Numeric(Call(e), s, a.Power)),
        Typing(ScalarFunctions.Square, (1, 1), "float", [ArithmeticOverflow], [Floats, Domains], (a, e, s) => a.Numeric(Call(e), s, a.Square)),
        Typing(ScalarFunctions.Exp, (1, 1), "float", [ArithmeticOverflow], [Floats, Domains], (a, e, s) => a.Numeric(Call(e), s, a.Exp)),
        Typing(ScalarFunctions.Sqrt, (1, 1), "float", [DomainError], [Floats, Domains], (a, e, s) => a.Numeric(Call(e), s, a.Sqrt)),
        Typing(ScalarFunctions.Log, (1, 2), "float", [DomainError], [Floats, Domains], (a, e, s) => a.Numeric(Call(e), s, a.Log)),
        Typing(ScalarFunctions.Log10, (1, 1), "float", [DomainError], [Floats, Domains], (a, e, s) => a.Numeric(Call(e), s, a.Log)),

        Typing(ScalarFunctions.Sin, (1, 1), "float", [], [Trigonometry], (a, e, s) => a.Numeric(Call(e), s, n => a.Trigonometric(n, domain: false))),
        Typing(ScalarFunctions.Cos, (1, 1), "float", [], [Trigonometry], (a, e, s) => a.Numeric(Call(e), s, n => a.Trigonometric(n, domain: false))),
        Typing(ScalarFunctions.Tan, (1, 1), "float", [], [Trigonometry], (a, e, s) => a.Numeric(Call(e), s, n => a.Trigonometric(n, domain: false))),
        Typing(ScalarFunctions.Cot, (1, 1), "float", [DomainError, ArithmeticOverflow], [Trigonometry], (a, e, s) => a.Numeric(Call(e), s, n => a.Trigonometric(n, domain: true, overflow: true))),
        Typing(ScalarFunctions.Asin, (1, 1), "float", [DomainError], [Trigonometry], (a, e, s) => a.Numeric(Call(e), s, n => a.Trigonometric(n, domain: true, bitInDomain: true))),
        Typing(ScalarFunctions.Acos, (1, 1), "float", [DomainError], [Trigonometry], (a, e, s) => a.Numeric(Call(e), s, n => a.Trigonometric(n, domain: true, bitInDomain: true))),
        Typing(ScalarFunctions.Atan, (1, 1), "float", [], [Trigonometry], (a, e, s) => a.Numeric(Call(e), s, n => a.Trigonometric(n, domain: false))),
        Typing(ScalarFunctions.Atn2, (2, 2), "float", [DomainError], [Trigonometry], (a, e, s) => a.Numeric(Call(e), s, n => a.Trigonometric(n, domain: true))),
        Typing(ScalarFunctions.Degrees, (1, 1), "int, bigint or float, as the argument; decimal(38, s or 18) of a decimal; money of money", [ArithmeticOverflow], [Angles, DecimalAngles], (a, e, s) => a.Numeric(Call(e), s, n => a.Angle(n, degrees: true))),
        Typing(ScalarFunctions.Radians, (1, 1), "int, bigint or float, as the argument; decimal(38, s or 18) of a decimal; money of money", [ArithmeticOverflow], [Angles, DecimalAngles], (a, e, s) => a.Numeric(Call(e), s, n => a.Angle(n, degrees: false))),
        Typing(ScalarFunctions.Pi, (0, 0), "float, never null", [], [Trigonometry], (a, e, s) => a.Typed(ScalarType.Of(BuiltInType.Float), [], e)),
        OnceAStatement(Typing(ScalarFunctions.Rand, (0, 1), "float", [ArithmeticOverflow], ["Rand_is_a_float_null_only_for_a_null_seed_or_one_that_overflows_int", "Rand_is_computed_once_for_each_call_in_a_query_not_for_each_row", Levels], (a, e, s) => a.Rand(Call(e), s), readsOnlyItsArguments: false)),

        // ---- conversions and choices ----
        Typing(ScalarFunctions.Cast, null, "the target type", [ArithmeticOverflow, IrNullRule.PrecisionLoss, IrNullRule.NullLiteral], ["Cast_and_convert_are_of_the_target_type_whatever_the_style", "The_conversion_chart_is_what_the_server_allows_implicitly_explicitly_or_not_at_all", LostPrecision], (a, e, s) => a.Cast(((CastCall)e).DataType, ((CastCall)e).Parameter, e, s)),
        Typing(ScalarFunctions.Convert, null, "the target type, whatever the style; null when the style is", [ArithmeticOverflow, IrNullRule.PrecisionLoss, IrNullRule.NullLiteral], ["Cast_and_convert_are_of_the_target_type_whatever_the_style", "A_null_style_makes_convert_and_try_convert_null_whatever_they_convert", LostPrecision], (a, e, s) => a.Cast(((ConvertCall)e).DataType, ((ConvertCall)e).Parameter, e, s, style: ((ConvertCall)e).Style)),
        Typing(ScalarFunctions.TryCast, null, "the target type", [FailedConversion, IrNullRule.PrecisionLoss, IrNullRule.NullLiteral], ["Try_cast_and_try_convert_are_null_when_the_conversion_fails", LostPrecisionUnderTry], (a, e, s) => a.Cast(((TryCastCall)e).DataType, ((TryCastCall)e).Parameter, e, s, attempt: true)),
        Typing(ScalarFunctions.TryConvert, null, "the target type, whatever the style; null when the style is", [FailedConversion, IrNullRule.PrecisionLoss, IrNullRule.NullLiteral], ["Try_cast_and_try_convert_are_null_when_the_conversion_fails", "A_null_style_makes_convert_and_try_convert_null_whatever_they_convert", LostPrecisionUnderTry], (a, e, s) => a.Cast(((TryConvertCall)e).DataType, ((TryConvertCall)e).Parameter, e, s, style: ((TryConvertCall)e).Style, attempt: true), needs: From110),
        Typing(ScalarFunctions.Parse, null, "the target type, a decimal as numeric; a null culture is an error", [], [Parsing, ParsedRefusals, ParsedCultures], (a, e, s) => a.Parsed(((ParseCall)e).DataType, ((ParseCall)e).StringValue, ((ParseCall)e).Culture, e, s, attempt: false)),
        Typing(ScalarFunctions.TryParse, null, "the target type, a decimal as numeric; a null culture is an error", [FailedConversion], [Parsing, ParsedRefusals, ParsedCultures], (a, e, s) => a.Parsed(((TryParseCall)e).DataType, ((TryParseCall)e).StringValue, ((TryParseCall)e).Culture, e, s, attempt: true)),
        Typing(ScalarFunctions.IsNull, (2, 2), "the first argument's type", [ArithmeticOverflow, IrNullRule.PrecisionLoss, IrNullRule.ComputedAgain], ["Isnull_converts_its_second_argument_to_the_firsts_type_cutting_a_string_short", Coalescing, LostPrecision, "Isnull_over_a_marked_clr_functions_value_can_be_null_where_something_tests_it"], (a, e, s) => a.IsNull(Call(e), s), otherForms: OtherForms.ExpressionNotModelled),
        Typing(ScalarFunctions.Coalesce, null, "the type of highest precedence over its arguments, or of the argument the server folds to", [ArithmeticOverflow, ReadTwice, IrNullRule.ComputedAgain, IrNullRule.NullLiteral], [Coalescing, "Coalesce_folds_to_its_first_constant_other_than_null_or_to_its_one_argument_left", "Coalesce_reads_a_subquery_twice_so_it_can_be_null_where_isnull_cannot", "Coalesce_of_a_column_a_marked_clr_function_computes_can_be_null", "Assigned_to_a_variable_coalesce_and_case_over_json_are_the_same_text_whether_or_not_the_server_folds_them"], (a, e, s) => a.Coalesce((CoalesceExpression)e, s)),
        Typing(ScalarFunctions.NullIf, null, "the first argument's type", [NullWhenEqual], ["Nullif_is_its_first_arguments_type_but_an_integer_literal_is_the_smallest_integer_holding_it"], (a, e, s) => a.NullIf((NullIfExpression)e, s)),
        Typing(ScalarFunctions.Iif, null, "the type of highest precedence over its results, or of the result the server folds to", [ArithmeticOverflow, IrNullRule.PrecisionLoss], [Choices, "A_case_folds_only_where_its_constants_decide_the_result_every_row_takes", LostPrecision], (a, e, s) => a.Iif((IIfCall)e, s)),
        Typing(ScalarFunctions.Choose, (2, null), "the type of highest precedence over its results", [OutOfRange, ArithmeticOverflow, IrNullRule.PrecisionLoss], [Choices, "Case_without_else_choose_out_of_range_and_nullif_of_equal_values_are_null", LostPrecision], (a, e, s) => a.Choose(Call(e), s), otherForms: OtherForms.ExpressionNotModelled),

        Typing(ScalarFunctions.Greatest, (1, null), "the values' type, when of one kind", [], [Extremes], (a, e, s) => a.Extreme(Call(e), s)),
        Typing(ScalarFunctions.Least, (1, null), "the values' type, when of one kind", [], [Extremes], (a, e, s) => a.Extreme(Call(e), s)),

        // ---- JSON ----
        Typing(ScalarFunctions.JsonValue, (2, 2), "nvarchar(4000), or the text of what JSON of known shape holds at its path", [JsonNullOrAbsent], ["Json_value_is_nvarchar_4000_and_null_for_a_json_null_a_missing_path_an_object_or_a_long_string", "Json_value_over_json_built_here_gives_its_scalars_as_text", "Json_value_gives_null_for_what_it_cannot_return_under_lax_and_errs_under_strict", Refusals], (a, e, s) => a.RefusedJsonDocument(Call(e), s) ?? a.TracedJsonValue(Call(e), s) ?? a.JsonValue(Call(e))),
        Typing(ScalarFunctions.JsonQuery, (1, 2), "the JSON it is given, or the object or array at its path, as JSON; unknown WITH ARRAY WRAPPER", [JsonNullOrAbsent], ["Under_json_query_coalesce_case_and_isnull_with_a_json_literal_give_the_json_of_the_branch_taken", "Json_query_with_a_path_gives_the_object_or_array_there_and_null_under_lax_for_anything_else", "Json_query_with_array_wrapper_wraps_what_it_finds_in_an_array_a_scalar_at_a_path_too"], (a, e, s) => a.JsonQueryCall(Call(e), s), readsOnlyItsArguments: false, otherForms: OtherForms.ExpressionNotModelled),
        Typing(ScalarFunctions.JsonObject, null, "an object of its keys, never null", [], ["Json_object_writes_a_repeated_literal_key_twice", "A_json_constructor_returning_json_is_the_constructor", "A_constructor_keeps_or_drops_nulls_by_its_option"], (a, e, s) => a.Constructor(Call(e), s, ScalarFunctions.JsonObject), readsOnlyItsArguments: false, reads: Clause.KeyValuePairs | Clause.NullOnNull | Clause.Returning),
        Typing(ScalarFunctions.JsonArray, null, "an array or tuple of its values, never null", [], ["A_json_constructor_returning_json_is_the_constructor", "A_constructor_keeps_or_drops_nulls_by_its_option"], (a, e, s) => a.Constructor(Call(e), s, ScalarFunctions.JsonArray), readsOnlyItsArguments: false, reads: Clause.NullOnNull | Clause.Returning),

        Typing(ScalarFunctions.IsJson, (1, 2), "int, 0 or 1", [], [Tests, ZeroOrOne], (a, e, s) => Within(a.IsJson(Call(e), s), 0, 1, "ISJSON")),
        Typing(ScalarFunctions.NewId, (0, 0), "uniqueidentifier, never null", [], [Tests], (a, e, s) => a.Typed(ScalarType.Of(BuiltInType.UniqueIdentifier), [], e), readsOnlyItsArguments: false),

        // ---- names ----
        Typing(ScalarFunctions.ParseName, (2, 2), "nvarchar(128)", [OutOfRange, ArithmeticOverflow], ["Parsename_is_nvarchar_128_and_null_for_a_part_it_cannot_find_or_a_name_it_cannot_read"], (a, e, s) => a.ParseName(Call(e), s)),

        // Without an id it names the database the call runs in, which the arguments don't say: it reads more than them.
        Typing(ScalarFunctions.DbName, (0, 1), "nvarchar(128), never null without an id", [OutOfRange, ArithmeticOverflow], ["Db_name_is_nvarchar_128_never_null_for_the_current_database_and_null_for_an_id_the_caller_cannot_see"], (a, e, s) => a.DbName(Call(e), s), readsOnlyItsArguments: false),

        // ---- regular expressions ----
        Typing(ScalarFunctions.RegexpReplace, (2, 6), "varchar(8000) or nvarchar(4000) as the string is, max when it is", [ArithmeticOverflow], [Expressions, "Regexp_replace_is_8000_bytes_or_max_of_its_strings_kind_and_cuts_a_longer_result_short"], (a, e, s) => a.RegexpReplace(Call(e), s)),
        Typing(ScalarFunctions.RegexpSubstr, (2, 6), "the string's length, varying", [OutOfRange, ArithmeticOverflow], [Expressions, "Regexp_substr_is_its_strings_length_varying_and_null_when_nothing_matches"], (a, e, s) => a.RegexpSubstr(Call(e), s)),
        Typing(ScalarFunctions.RegexpInstr, (2, 7), "int, from 0", [ArithmeticOverflow], [Expressions, Matches], (a, e, s) => Within(a.RegexpPosition(Call(e), s, ScalarFunctions.RegexpInstr), 0, int.MaxValue, "REGEXP_INSTR")),
        Typing(ScalarFunctions.RegexpCount, (2, 4), "int, from 0", [ArithmeticOverflow], [Expressions, Matches], (a, e, s) => Within(a.RegexpPosition(Call(e), s, ScalarFunctions.RegexpCount), 0, int.MaxValue, "REGEXP_COUNT")),
        Typing(ScalarFunctions.RegexpLike, null, "not modelled: a condition, refused as a value", [], ["Regexp_like_is_a_condition_refused_as_a_value"], (a, e, s) => a.NotModelled(e, "REGEXP_LIKE is a condition, as in WHERE or CASE WHEN, and the server refuses it as a value (156)."), readsOnlyItsArguments: false),

        // ---- bits, Base64 and collations (Typer.BitsAndBase64.cs) ----
        Typing(ScalarFunctions.LeftShift, (2, 2), "its value's type, varbinary(8000) of a max", [], [BitsKept, BitRefusals, BitLevels], (a, e, s) => a.BitsChanged(Call(e), s)),
        Typing(ScalarFunctions.RightShift, (2, 2), "its value's type, varbinary(8000) of a max", [], [BitsKept, BitRefusals, BitLevels], (a, e, s) => a.BitsChanged(Call(e), s)),
        Typing(ScalarFunctions.BitCount, (1, 1), "bigint, from 0 to its value's bits", [], ["Bit_count_is_a_bigint_from_0_to_the_bits_its_value_has", BitRefusals, BitLevels], (a, e, s) => a.BitCount(Call(e), s)),
        Typing(ScalarFunctions.GetBit, (2, 2), "bit", [], [BitsKept, BitRefusals, StillFails, BitLevels], (a, e, s) => a.BitAt(Call(e), s)),
        Typing(ScalarFunctions.SetBit, (2, 3), "its value's type, varbinary(8000) of a max", [], [BitsKept, BitRefusals, StillFails, BitLevels], (a, e, s) => a.BitsChanged(Call(e), s)),
        Typing(ScalarFunctions.Base64Encode, (1, 2), "varchar(8000), max of a value that may pass 6,000 bytes", [], ["Base64_encode_is_varchar_8000_or_max_past_6000_bytes_and_reads_a_null_flag_as_0", BitLevels], (a, e, s) => a.Base64Encode(Call(e), s)),
        Typing(ScalarFunctions.Base64Decode, (1, 1), "varbinary(8000), max of max", [], ["Base64_decode_is_varbinary_8000_or_max_and_text_that_is_not_base64_is_an_error", StillFails, BitLevels], (a, e, s) => a.Base64Decode(Call(e), s)),
        Typing(ScalarFunctions.TertiaryWeights, (1, 1), "varbinary, two bytes for each of its string's length", [OutOfRange], ["Tertiary_weights_is_two_bytes_a_character_and_null_unless_its_collation_has_them", BitLevels], (a, e, s) => a.TertiaryWeights(Call(e), s)),
        Typing(ScalarFunctions.CollationProperty, null, "not modelled: sql_variant", [], ["Collationproperty_is_sql_variant", BitLevels], (a, e, s) => a.Variant(e)),

        // ---- formatting, checksums and tests (Typer.Formatting.cs) ----
        Typing(ScalarFunctions.Format, (2, 3), "nvarchar(4000)", [OutOfRange], [Formatted, "Format_refuses_a_value_that_is_not_a_number_or_a_date_and_a_format_or_culture_that_is_not_a_string", Levels], (a, e, s) => a.Format(Call(e), s)),
        Typing(ScalarFunctions.Checksum, (1, null), "int, never null", [], [Checksums, Levels], (a, e, s) => a.Checksum(Call(e), s, binary: false)),
        Typing(ScalarFunctions.BinaryChecksum, (1, null), "int, never null", [], [Checksums, Levels], (a, e, s) => a.Checksum(Call(e), s, binary: true)),
        Typing(ScalarFunctions.IsNumeric, (1, 1), "int, 0 or 1, never null", [], ["Isnumeric_is_an_int_of_0_or_1_never_null_even_for_null", Levels], (a, e, s) => Within(a.IsNumeric(Call(e), s), 0, 1, "ISNUMERIC")),

        // ---- JSON paths and UNISTR (Typer.JsonPaths.cs, Typer.StringFunctions.cs) ----
        Typing(ScalarFunctions.JsonPathExists, (2, 2), "int, 0 or 1", [], ["Json_path_exists_is_an_int_of_0_or_1_and_null_only_for_a_null_document", PathLevels], (a, e, s) => Within(a.JsonPathExists(Call(e), s), 0, 1, "JSON_PATH_EXISTS")),
        Typing(ScalarFunctions.JsonModify, (3, 3), "nvarchar(max) holding JSON where its document is known to be JSON, json of a json document, nested as JSON; the document's shape with the value written, where both are known", [], ["Json_modify_is_nvarchar_max_or_json_of_a_json_document_and_null_only_for_a_null_document", "Json_modify_nests_as_json_in_for_json_and_the_constructors_but_not_through_a_variable", "Json_modify_replaces_a_key_in_its_place_and_adds_a_new_one_at_the_end_of_its_object", PathLevels], (a, e, s) => a.JsonModify(Call(e), s)),
        Typing(ScalarFunctions.JsonContains, (2, 4), "int, 0 or 1; NULL where the path finds nothing", [JsonNullOrAbsent], ["Json_contains_is_0_or_1_null_where_its_path_finds_nothing_and_0_for_a_null_search_value", "Json_contains_refuses_what_it_cannot_read_and_is_there_at_every_compatibility_level"], (a, e, s) => Within(a.JsonContains(Call(e), s), 0, 1, "JSON_CONTAINS")),
        Typing(ScalarFunctions.Unistr, (1, 2), "the string's length, varying", [], ["Unistr_keeps_its_strings_type_and_length_varying_and_is_null_only_for_a_null_argument", PathLevels], (a, e, s) => a.Unistr(Call(e), s)),

        // ---- fuzzy matching (Typer.FuzzyMatching.cs) ----
        Typing(ScalarFunctions.EditDistance, (2, 3), "int, from 0; at most the longer declared length of its strings, and m + 1 for a literal maximum m from 0", [ArithmeticOverflow], [Fuzzy, FuzzyRanges, FuzzyMaximum, FuzzyLength, FuzzyRefusals, FuzzyLevels], (a, e, s) => a.EditDistance(Call(e), s)),
        Typing(ScalarFunctions.EditDistanceSimilarity, (2, 2), "int, 0 to 100", [], [Fuzzy, FuzzyRanges, FuzzyRefusals, FuzzyLevels], (a, e, s) => Within(a.FuzzyMatch(Call(e), s, ScalarType.Of(BuiltInType.Int)), 0, 100, "EDIT_DISTANCE_SIMILARITY")),
        Typing(ScalarFunctions.JaroWinklerDistance, (2, 2), "float, 0 to 1", [], [Fuzzy, FuzzyRanges, FuzzyRefusals, FuzzyLevels], (a, e, s) => Within(a.FuzzyMatch(Call(e), s, ScalarType.Of(BuiltInType.Float)), 0, 1, "JARO_WINKLER_DISTANCE")),
        Typing(ScalarFunctions.JaroWinklerSimilarity, (2, 2), "int, 0 to 100", [], [Fuzzy, FuzzyRanges, FuzzyRefusals, FuzzyLevels], (a, e, s) => Within(a.FuzzyMatch(Call(e), s, ScalarType.Of(BuiltInType.Int)), 0, 100, "JARO_WINKLER_SIMILARITY")),

        // ---- vectors (Typer.Vectors.cs) ----
        Typing(ScalarFunctions.VectorDistance, (3, 3), "float; NULL past real's range unless the metric is the literal 'cosine'", [ArithmeticOverflow], [VectorNulls, VectorSums, VectorRefusals, VectorLevels], (a, e, s) => a.VectorFunction(Call(e), s, ScalarFunctions.VectorDistance)),
        Typing(ScalarFunctions.VectorNorm, (2, 2), "float; NULL past real's range unless the norm is the literal 'norminf'", [ArithmeticOverflow], [VectorNulls, VectorSums, VectorRefusals, VectorLevels], (a, e, s) => a.VectorFunction(Call(e), s, ScalarFunctions.VectorNorm)),
        Typing(ScalarFunctions.VectorNormalize, (2, 2), "vector of its argument's dimensions, JSON text of reals; NULL past real's range unless the norm is the literal 'norminf'", [ArithmeticOverflow], [VectorNulls, "A_vector_scaled_by_its_norm_keeps_its_dimensions_and_a_zero_vector_stays_zero", VectorRefusals, VectorLevels], (a, e, s) => a.VectorFunction(Call(e), s, ScalarFunctions.VectorNormalize)),
        Typing(ScalarFunctions.VectorProperty, (2, 2), "not modelled: sql_variant", [], ["Vectorproperty_is_sql_variant_and_null_for_a_property_it_does_not_know", VectorLevels], (a, e, s) => a.Variant(e)),
        Typing(ScalarFunctions.AiGenerateEmbeddings, null, "JSON text, its content the model's", [FunctionResult], ["Ai_generate_embeddings_is_json_and_compiles_without_calling_its_model"], (a, e, s) => e is AIGenerateEmbeddingsFunctionCall call ? a.Embeddings(call, s) : a.NotModelled(e, "no function of this name can be called."), readsOnlyItsArguments: false),

        // ---- graph ids (Typer.GraphIds.cs) ----
        Typing(ScalarFunctions.ObjectIdFromNodeId, (1, 1), "int; NULL for text that is no node id of an existing table", [OutOfRange], [IdReads, IdReadRefusals], (a, e, s) => a.GraphIdPart(Call(e), s, ScalarType.Of(BuiltInType.Int)), readsOnlyItsArguments: false),
        Typing(ScalarFunctions.ObjectIdFromEdgeId, (1, 1), "int; NULL for text that is no edge id of an existing table", [OutOfRange], [IdReads, IdReadRefusals], (a, e, s) => a.GraphIdPart(Call(e), s, ScalarType.Of(BuiltInType.Int)), readsOnlyItsArguments: false),
        Typing(ScalarFunctions.GraphIdFromNodeId, (1, 1), "bigint; NULL for text that is no node id of an existing table", [OutOfRange], [IdReads, IdReadRefusals], (a, e, s) => a.GraphIdPart(Call(e), s, ScalarType.Of(BuiltInType.BigInt)), readsOnlyItsArguments: false),
        Typing(ScalarFunctions.GraphIdFromEdgeId, (1, 1), "bigint; NULL for text that is no edge id of an existing table", [OutOfRange], [IdReads, IdReadRefusals], (a, e, s) => a.GraphIdPart(Call(e), s, ScalarType.Of(BuiltInType.BigInt)), readsOnlyItsArguments: false),
        Typing(ScalarFunctions.NodeIdFromParts, (2, 2), "a node id, JSON text of its object; NULL for an object that is no node table", [OutOfRange], [IdBuilds, IdBuildRefusals], (a, e, s) => a.GraphIdFromParts(Call(e), s, "node"), readsOnlyItsArguments: false),
        Typing(ScalarFunctions.EdgeIdFromParts, (2, 2), "an edge id, JSON text of its object; NULL for an object that is no edge table", [OutOfRange], [IdBuilds, IdBuildRefusals], (a, e, s) => a.GraphIdFromParts(Call(e), s, "edge"), readsOnlyItsArguments: false),

        // ---- aggregates ----
        AggregateRow(AggregateFunctions.Count, (1, 1), "int", [CountOverflow], ["Count_over_more_rows_than_int_holds_is_null_under_the_callers_ansi_warnings_and_arithabort_off", OneRow, "Distinct_and_all_in_an_aggregate_keep_its_type_and_when_it_is_null"], (a, e, s) => a.Count(Call(e), s, big: false), reads: Clause.Distinct),
        AggregateRow(AggregateFunctions.CountBig, (1, 1), "bigint, never null", [], ["Count_over_more_rows_than_int_holds_is_null_under_the_callers_ansi_warnings_and_arithabort_off", "Distinct_and_all_in_an_aggregate_keep_its_type_and_when_it_is_null"], (a, e, s) => a.Count(Call(e), s, big: true), reads: Clause.Distinct),
        AggregateRow(AggregateFunctions.Sum, (1, 1), "the argument's type, widened", [EmptyAggregate, ArithmeticOverflow, IrNullRule.ComputedAgain], ["Sum_widens_its_argument", "Distinct_and_all_in_an_aggregate_keep_its_type_and_when_it_is_null"], (a, e, s) => a.Sum(Call(e), s), reads: Clause.Distinct),
        AggregateRow(AggregateFunctions.Avg, (1, 1), "the argument's type, widened", [EmptyAggregate, ArithmeticOverflow, IrNullRule.PrecisionLoss, IrNullRule.ComputedAgain], ["Avg_is_typed_by_its_argument_with_or_without_a_window", "Avg_is_null_over_no_rows_and_overflows_as_sum_does", LostPrecision, "Distinct_and_all_in_an_aggregate_keep_its_type_and_when_it_is_null"], (a, e, s) => a.Average(Call(e), s, AggregateFunctions.Avg), reads: Clause.Distinct),
        AggregateRow(AggregateFunctions.Min, (1, 1), "the argument, with its facets", [EmptyAggregate, IrNullRule.ComputedAgain], [OneRow, "Min_and_max_of_a_bit_are_refused_with_or_without_a_window", "Distinct_and_all_in_an_aggregate_keep_its_type_and_when_it_is_null"], (a, e, s) => a.MinOrMax(Call(e), s, AggregateFunctions.Min), reads: Clause.Distinct),
        AggregateRow(AggregateFunctions.Max, (1, 1), "the argument, with its facets", [EmptyAggregate, IrNullRule.ComputedAgain], [OneRow, "Min_and_max_of_a_bit_are_refused_with_or_without_a_window", "Distinct_and_all_in_an_aggregate_keep_its_type_and_when_it_is_null"], (a, e, s) => a.MinOrMax(Call(e), s, AggregateFunctions.Max), reads: Clause.Distinct),
        AggregateRow(AggregateFunctions.Stdev, (1, 1), "float", [EmptyAggregate, TooFewValues, ArithmeticOverflow, IrNullRule.ComputedAgain], [Statistics, "The_statistical_aggregates_overflow_only_over_float", "Distinct_and_all_in_an_aggregate_keep_its_type_and_when_it_is_null"], (a, e, s) => a.Average(Call(e), s, AggregateFunctions.Stdev), reads: Clause.Distinct),
        AggregateRow(AggregateFunctions.StdevP, (1, 1), "float", [EmptyAggregate, ArithmeticOverflow, IrNullRule.ComputedAgain], [Statistics, "Distinct_and_all_in_an_aggregate_keep_its_type_and_when_it_is_null"], (a, e, s) => a.Average(Call(e), s, AggregateFunctions.StdevP), reads: Clause.Distinct),
        AggregateRow(AggregateFunctions.Var, (1, 1), "float", [EmptyAggregate, TooFewValues, ArithmeticOverflow, IrNullRule.ComputedAgain], [Statistics, "Distinct_and_all_in_an_aggregate_keep_its_type_and_when_it_is_null"], (a, e, s) => a.Average(Call(e), s, AggregateFunctions.Var), reads: Clause.Distinct),
        AggregateRow(AggregateFunctions.VarP, (1, 1), "float", [EmptyAggregate, ArithmeticOverflow, IrNullRule.ComputedAgain], [Statistics, "Distinct_and_all_in_an_aggregate_keep_its_type_and_when_it_is_null"], (a, e, s) => a.Average(Call(e), s, AggregateFunctions.VarP), reads: Clause.Distinct),
        AggregateRow(AggregateFunctions.StringAgg, (2, 2), "varchar(8000) or nvarchar(4000), max over max", [EmptyAggregate, IrNullRule.ComputedAgain], ["String_agg_is_8000_bytes_unless_max_and_null_over_no_rows_or_only_nulls", "String_agg_past_its_limit_is_an_error_even_under_the_callers_ansi_warnings_and_arithabort_off", Refusals, "String_agg_within_group_keeps_its_type_and_when_it_is_null"], (a, e, s) => a.StringAggregate(Call(e), s), reads: Clause.WithinGroup),
        AggregateRow(AggregateFunctions.ChecksumAgg, null, "not modelled: an aggregate, so one row without GROUP BY", [], [OtherAggregates], (a, e, s) => a.AggregateNotModelled(Call(e))),
        AggregateRow(AggregateFunctions.Grouping, null, "not modelled: an aggregate", [], ["Rollup_cube_and_grouping_sets_add_rows_whose_grouped_columns_are_null"], (a, e, s) => a.AggregateNotModelled(Call(e))),
        AggregateRow(AggregateFunctions.GroupingId, null, "not modelled: an aggregate", [], [OtherAggregates], (a, e, s) => a.AggregateNotModelled(Call(e))),
        AggregateRow(AggregateFunctions.ApproxCountDistinct, null, "not modelled: an aggregate, so one row without GROUP BY", [], [OtherAggregates], (a, e, s) => a.AggregateNotModelled(Call(e))),
        AggregateRow(AggregateFunctions.Product, (1, 1), "the argument's type, widened, a decimal with places to (38,6)", [EmptyAggregate, ArithmeticOverflow, IrNullRule.PrecisionLoss, IrNullRule.ComputedAgain], [Products, ProductNulls, ProductRefusals, ApproximateLevels], (a, e, s) => a.Product(Call(e), s), reads: Clause.Distinct),
        AggregateRow(AggregateFunctions.ApproxPercentileCont, (1, 1), "float", [EmptyAggregate, IrNullRule.ComputedAgain], [Approximate, ProductRefusals, ApproximateLevels, ApproximateOnce, ApproximateGroups], (a, e, s) => a.ApproximatePercentile(Call(e), s, discrete: false), reads: Clause.WithinGroup, needs: PercentileFrom110),
        AggregateRow(AggregateFunctions.ApproxPercentileDisc, (1, 1), "the argument, with its facets", [EmptyAggregate, IrNullRule.ComputedAgain], [Approximate, ProductRefusals, ApproximateLevels, ApproximateOnce, ApproximateGroups, "Approx_percentile_disc_gives_a_value_of_its_input"], (a, e, s) => a.ApproximatePercentile(Call(e), s, discrete: true), reads: Clause.WithinGroup, needs: PercentileFrom110),
        AggregateRow(AggregateFunctions.JsonArrayAgg, null, "an array of its values, null over no rows", [EmptyAggregate, IrNullRule.ComputedAgain], ["Json_arrayagg_follows_its_order_by", "A_json_constructor_returning_json_is_the_constructor", "An_aggregate_keeps_or_drops_nulls_by_its_option"], (a, e, s) => a.Constructor(Call(e), s, AggregateFunctions.JsonArrayAgg), reads: Clause.NullOnNull | Clause.Returning | Clause.JsonOrderBy),
        AggregateRow(AggregateFunctions.JsonObjectAgg, null, "an object of its keys, null over no rows", [EmptyAggregate, IrNullRule.ComputedAgain], ["Json_objectagg_keeps_every_duplicate_key", "A_json_constructor_returning_json_is_the_constructor", "An_aggregate_keeps_or_drops_nulls_by_its_option"], (a, e, s) => a.Constructor(Call(e), s, AggregateFunctions.JsonObjectAgg), reads: Clause.KeyValuePairs | Clause.NullOnNull | Clause.Returning),

        // ---- window functions ----
        WindowRow(WindowFunctions.RowNumber, (0, 0), "bigint, never null", [], [Windowed, Ranking], new WindowRule(WindowResult.Fixed, BuiltInType.BigInt)),
        WindowRow(WindowFunctions.Rank, (0, 0), "bigint, never null", [], [Windowed, Ranking], new WindowRule(WindowResult.Fixed, BuiltInType.BigInt)),
        WindowRow(WindowFunctions.DenseRank, (0, 0), "bigint, never null", [], [Windowed, Ranking], new WindowRule(WindowResult.Fixed, BuiltInType.BigInt)),
        WindowRow(WindowFunctions.NTile, (1, 1), "bigint, never null", [], [Windowed, Ranking], new WindowRule(WindowResult.Fixed, BuiltInType.BigInt)),
        WindowRow(WindowFunctions.Count, (1, 1), "int", [CountOverflow], [Windowed], new WindowRule(WindowResult.Fixed, BuiltInType.Int, CountOverflow: true)),
        WindowRow(WindowFunctions.CountBig, (1, 1), "bigint, never null", [], [Windowed], new WindowRule(WindowResult.Fixed, BuiltInType.BigInt)),
        WindowRow(WindowFunctions.Sum, (1, 1), "as the aggregate", [ArithmeticOverflow, EmptyFrame], [Windowed, Frames], new WindowRule(WindowResult.Sum, EmptyFrame: true)),
        WindowRow(WindowFunctions.Avg, (1, 1), "as the aggregate", [ArithmeticOverflow, IrNullRule.PrecisionLoss, EmptyFrame], ["Avg_is_typed_by_its_argument_with_or_without_a_window", LostPrecision], new WindowRule(WindowResult.Statistic, EmptyFrame: true, Average: true)),
        WindowRow(WindowFunctions.Stdev, (1, 1), "float", [TooFewValues, ArithmeticOverflow, EmptyFrame], [Statistics], new WindowRule(WindowResult.Statistic, EmptyFrame: true, TooFewValues: true)),
        WindowRow(WindowFunctions.StdevP, (1, 1), "float", [ArithmeticOverflow, EmptyFrame], [Statistics], new WindowRule(WindowResult.Statistic, EmptyFrame: true)),
        WindowRow(WindowFunctions.Var, (1, 1), "float", [TooFewValues, ArithmeticOverflow, EmptyFrame], [Statistics], new WindowRule(WindowResult.Statistic, EmptyFrame: true, TooFewValues: true)),
        WindowRow(WindowFunctions.VarP, (1, 1), "float", [ArithmeticOverflow, EmptyFrame], [Statistics], new WindowRule(WindowResult.Statistic, EmptyFrame: true)),
        WindowRow(WindowFunctions.Min, (1, 1), "the argument, with its facets", [EmptyFrame], [Windowed, "Min_and_max_of_a_bit_are_refused_with_or_without_a_window"], new WindowRule(WindowResult.Argument, EmptyFrame: true, RefusesBit: true)),
        WindowRow(WindowFunctions.Max, (1, 1), "the argument, with its facets", [EmptyFrame], [Windowed, "Min_and_max_of_a_bit_are_refused_with_or_without_a_window"], new WindowRule(WindowResult.Argument, EmptyFrame: true, RefusesBit: true)),
        WindowRow(WindowFunctions.FirstValue, (1, 1), "the argument, with its facets", [EmptyFrame], [Windowed, Frames, Respected, FirstIgnoringNulls], new WindowRule(WindowResult.Argument, EmptyFrame: true, AnotherRow: true), reads: Clause.NullTreatment),
        WindowRow(WindowFunctions.LastValue, (1, 1), "the argument, with its facets", [EmptyFrame], [Windowed, Frames, Respected, FirstIgnoringNulls], new WindowRule(WindowResult.Argument, EmptyFrame: true, AnotherRow: true), reads: Clause.NullTreatment),
        WindowRow(WindowFunctions.Lag, (1, 3), "the argument's type, its facets without a default", [WindowEdge, ArithmeticOverflow, IrNullRule.PrecisionLoss], ["Lag_and_lead_are_null_past_the_partitions_edge_unless_a_default_is_given_which_is_converted_to_the_columns_type", LostPrecision, Respected, RowsIgnoringNulls, EdgeIgnoringNulls, OffsetZeroIgnoringNulls], new WindowRule(WindowResult.Offset, AnotherRow: true), reads: Clause.NullTreatment),
        WindowRow(WindowFunctions.Lead, (1, 3), "the argument's type, its facets without a default", [WindowEdge, ArithmeticOverflow, IrNullRule.PrecisionLoss], [Windowed, Respected, RowsIgnoringNulls, EdgeIgnoringNulls, OffsetZeroIgnoringNulls], new WindowRule(WindowResult.Offset, AnotherRow: true), reads: Clause.NullTreatment),
        WindowRow(WindowFunctions.PercentileCont, (1, 1), "float", [], [Ranking, Refusals], new WindowRule(WindowResult.PercentileBetweenValues), reads: Clause.WithinGroup, needs: PercentileFrom110),
        WindowRow(WindowFunctions.PercentileDisc, (1, 1), "the argument, with its facets", [], [Ranking, Refusals], new WindowRule(WindowResult.PercentileOfValues), reads: Clause.WithinGroup, needs: PercentileFrom110),
        WindowRow(WindowFunctions.Product, (1, 1), "as the aggregate", [ArithmeticOverflow, IrNullRule.PrecisionLoss, EmptyFrame], [Products, "Product_over_a_window_is_null_over_an_empty_frame_and_refuses_distinct"], new WindowRule(WindowResult.Product, EmptyFrame: true)),
        WindowRow(WindowFunctions.CumeDist, (0, 0), "float, 0 to 1, never null", [], [Places, PlaceRefusals], new WindowRule(WindowResult.Fraction)),
        WindowRow(WindowFunctions.PercentRank, (0, 0), "float, 0 to 1, never null", [], [Places, PlaceRefusals], new WindowRule(WindowResult.Fraction)),

        // ---- the session and the database (Typer.Session.cs) ----
        Typing(ScalarFunctions.RowCount, null, "int, never null", [], [Counters], (a, e, s) => a.Typed(ScalarType.Of(BuiltInType.Int), [], e), readsOnlyItsArguments: false),
        OnceAStatement(Typing(ScalarFunctions.RowCountBig, (0, 0), "bigint, never null", [], [Counters], (a, e, s) => a.Typed(ScalarType.Of(BuiltInType.BigInt), [], e), readsOnlyItsArguments: false)),
        Typing(ScalarFunctions.TranCount, null, "int, never null", [], [Counters], (a, e, s) => a.Typed(ScalarType.Of(BuiltInType.Int), [], e), readsOnlyItsArguments: false),
        Typing(ScalarFunctions.TransactionState, (0, 0), "smallint, -1, 0 or 1, never null", [], ["Xact_state_is_a_smallint_of_minus_1_0_or_1_and_never_null_in_any_state"], (a, e, s) => a.TransactionState(e), readsOnlyItsArguments: false),
        Typing(ScalarFunctions.Error, null, "int, never null", [], [Counters], (a, e, s) => a.Typed(ScalarType.Of(BuiltInType.Int), [], e), readsOnlyItsArguments: false),
        Typing(ScalarFunctions.ScopeIdentity, (0, 0), "numeric(38,0)", [SessionState], [Identities], (a, e, s) => a.Typed(Identity, [a.SessionStateAt(e, "NULL before an insert gives an identity in this scope, and after an insert into a table without one")], e), readsOnlyItsArguments: false),
        Typing(ScalarFunctions.Identity, null, "numeric(38,0)", [SessionState], [Identities], (a, e, s) => a.Typed(Identity, [a.SessionStateAt(e, "NULL before an insert gives an identity in this session, and after an insert into a table without one")], e), readsOnlyItsArguments: false),
        Typing(ScalarFunctions.ErrorMessage, (0, 0), "nvarchar(4000)", [SessionState], [Errors], (a, e, s) => a.Typed(new ScalarType(BuiltInType.NVarChar, 4000), [a.SessionStateAt(e, OutsideCatch)], e), readsOnlyItsArguments: false),
        Typing(ScalarFunctions.ErrorNumber, (0, 0), "int", [SessionState], [Errors], (a, e, s) => a.Typed(ScalarType.Of(BuiltInType.Int), [a.SessionStateAt(e, OutsideCatch)], e), readsOnlyItsArguments: false),
        Typing(ScalarFunctions.ErrorSeverity, (0, 0), "int", [SessionState], [Errors], (a, e, s) => a.Typed(ScalarType.Of(BuiltInType.Int), [a.SessionStateAt(e, OutsideCatch)], e), readsOnlyItsArguments: false),
        Typing(ScalarFunctions.ErrorState, (0, 0), "int", [SessionState], [Errors], (a, e, s) => a.Typed(ScalarType.Of(BuiltInType.Int), [a.SessionStateAt(e, OutsideCatch)], e), readsOnlyItsArguments: false),
        Typing(ScalarFunctions.ErrorLine, (0, 0), "int", [SessionState], [Errors], (a, e, s) => a.Typed(ScalarType.Of(BuiltInType.Int), [a.SessionStateAt(e, OutsideCatch)], e), readsOnlyItsArguments: false),
        Typing(ScalarFunctions.ErrorProcedure, (0, 0), "nvarchar(128)", [SessionState], [Errors], (a, e, s) => a.Typed(Sysname, [a.SessionStateAt(e, "NULL outside a CATCH, and inside one for an error raised outside a module")], e), readsOnlyItsArguments: false),
        Typing(ScalarFunctions.IdentCurrent, (1, 1), "numeric(38,0)", [OutOfRange], ["Ident_current_is_numeric_38_0_and_null_for_a_table_without_an_identity_a_missing_one_or_one_the_caller_cannot_see"], (a, e, s) => a.IdentCurrent(Call(e), s), readsOnlyItsArguments: false),
        Typing(ScalarFunctions.NextValueFor, null, "the sequence's type, never null", [], ["Next_value_for_is_its_sequences_type_never_null_and_an_error_once_a_sequence_without_cycle_is_spent", "An_unqualified_sequence_in_a_procedure_is_looked_for_in_the_procedures_schema_then_dbo"], (a, e, s) => a.NextValueFor((NextValueForExpression)e), readsOnlyItsArguments: false),
        Typing(ScalarFunctions.UserName, (1, 1), "nvarchar(128)", [OutOfRange, ArithmeticOverflow], ["User_name_of_an_id_is_nvarchar_128_and_null_for_an_id_that_names_no_user"], (a, e, s) => a.UserName(Call(e), s), readsOnlyItsArguments: false),
        Typing(ScalarFunctions.Spid, null, "smallint, never null", [], [NeverNull, Restarted], (a, e, s) => a.Typed(ScalarType.Of(BuiltInType.SmallInt), [], e), readsOnlyItsArguments: false),
        Typing(ScalarFunctions.ProcId, null, "int, never null", [], [NeverNull, Restarted], (a, e, s) => a.Typed(ScalarType.Of(BuiltInType.Int), [], e), readsOnlyItsArguments: false),
        Typing(ScalarFunctions.NestLevel, null, "int, never null", [], [NeverNull, Restarted], (a, e, s) => a.Typed(ScalarType.Of(BuiltInType.Int), [], e), readsOnlyItsArguments: false),
        Typing(ScalarFunctions.Options, null, "int, never null", [], [NeverNull, Restarted], (a, e, s) => a.Typed(ScalarType.Of(BuiltInType.Int), [], e), readsOnlyItsArguments: false),
        Typing(ScalarFunctions.TextSize, null, "int, never null", [], [NeverNull, Restarted], (a, e, s) => a.Typed(ScalarType.Of(BuiltInType.Int), [], e), readsOnlyItsArguments: false),
        Typing(ScalarFunctions.LockTimeout, null, "int, never null", [], [NeverNull, Restarted], (a, e, s) => a.Typed(ScalarType.Of(BuiltInType.Int), [], e), readsOnlyItsArguments: false),
        Typing(ScalarFunctions.MaxConnections, null, "int, never null", [], [NeverNull, Restarted], (a, e, s) => a.Typed(ScalarType.Of(BuiltInType.Int), [], e), readsOnlyItsArguments: false),
        Typing(ScalarFunctions.MaxPrecision, null, "tinyint, never null", [], [NeverNull, Restarted], (a, e, s) => a.Typed(ScalarType.Of(BuiltInType.TinyInt), [], e), readsOnlyItsArguments: false),
        Typing(ScalarFunctions.LangId, null, "smallint, never null", [], [NeverNull, Restarted], (a, e, s) => a.Typed(ScalarType.Of(BuiltInType.SmallInt), [], e), readsOnlyItsArguments: false),
        Typing(ScalarFunctions.Dbts, null, "varbinary(8), never null", [], [NeverNull, Restarted], (a, e, s) => a.Typed(RowversionValue, [], e), readsOnlyItsArguments: false),
        Typing(ScalarFunctions.MinActiveRowversion, (0, 0), "varbinary(8), never null", [], [NeverNull, Restarted], (a, e, s) => a.Typed(RowversionValue, [], e), readsOnlyItsArguments: false),
        Typing(ScalarFunctions.HostId, (0, 0), "char(10), never null", [], [NeverNull, Restarted], (a, e, s) => a.TypedPadded(new ScalarType(BuiltInType.Char, 10), [], e), readsOnlyItsArguments: false),
        Typing(ScalarFunctions.CurrentRequestId, (0, 0), "int, never null", [], [NeverNull, Restarted], (a, e, s) => a.Typed(ScalarType.Of(BuiltInType.Int), [], e), readsOnlyItsArguments: false),
        Typing(ScalarFunctions.AppName, (0, 0), "nvarchar(128), never null", [], [NoNames, NeverNull, Restarted], (a, e, s) => a.Typed(Sysname, [], e), readsOnlyItsArguments: false),
        Typing(ScalarFunctions.HostName, (0, 0), "nvarchar(128), never null", [], [NoNames, NeverNull, Restarted], (a, e, s) => a.Typed(Sysname, [], e), readsOnlyItsArguments: false),
        Typing(ScalarFunctions.CurrentTransactionId, (0, 0), "bigint, never null", [], [NeverNull, Restarted], (a, e, s) => a.Typed(ScalarType.Of(BuiltInType.BigInt), [], e), readsOnlyItsArguments: false),
        Typing(ScalarFunctions.Version, null, "nvarchar(300), never null", [], [NeverNull, Restarted], (a, e, s) => a.Typed(new ScalarType(BuiltInType.NVarChar, 300), [], e), readsOnlyItsArguments: false),
        Typing(ScalarFunctions.Language, null, "nvarchar(128), never null", [], [NeverNull, Restarted], (a, e, s) => a.Typed(Sysname, [], e), readsOnlyItsArguments: false),
        Typing(ScalarFunctions.ServerName, null, "nvarchar(128)", [SessionState], [Restarted, "The_session_and_server_functions_are_there_at_every_compatibility_level"], (a, e, s) => a.Typed(Sysname, [a.SessionStateAt(e, "NULL on a server with no local name")], e), readsOnlyItsArguments: false),
        Typing(ScalarFunctions.CurrentTimeZone, (0, 0), "nvarchar(128); no NULL was observed, on Linux only", [SessionState], [TimeZones, "The_session_and_server_functions_are_there_at_every_compatibility_level"], (a, e, s) => a.TimeZone(e), readsOnlyItsArguments: false),
        Typing(ScalarFunctions.CurrentTimeZoneId, (0, 0), "nvarchar(128); no NULL was observed, on Linux only", [SessionState], [TimeZones, "The_session_and_server_functions_are_there_at_every_compatibility_level"], (a, e, s) => a.TimeZone(e), readsOnlyItsArguments: false),
        Typing(ScalarFunctions.ServiceName, null, "not modelled: a named instance's, on Windows, not observed", [], [Restarted, "The_session_and_server_functions_are_there_at_every_compatibility_level"], (a, e, s) => a.NotModelled(e, "@@SERVICENAME is nvarchar(128), but whether it can be NULL depends on the installation, and a named instance on Windows has not been observed."), readsOnlyItsArguments: false),

        // Each counts from the server's start, so the state past the largest int was not observed.
        Typing(ScalarFunctions.Connections, null, "int", [ArithmeticOverflow], [ServerCounts, Restarted], (a, e, s) => a.ServerCounter(e), readsOnlyItsArguments: false),
        Typing(ScalarFunctions.CpuBusy, null, "int", [ArithmeticOverflow], [ServerCounts, Restarted], (a, e, s) => a.ServerCounter(e), readsOnlyItsArguments: false),
        Typing(ScalarFunctions.Idle, null, "int", [ArithmeticOverflow], [ServerCounts, Restarted], (a, e, s) => a.ServerCounter(e), readsOnlyItsArguments: false),
        Typing(ScalarFunctions.IoBusy, null, "int", [ArithmeticOverflow], [ServerCounts, Restarted], (a, e, s) => a.ServerCounter(e), readsOnlyItsArguments: false),
        Typing(ScalarFunctions.PackReceived, null, "int", [ArithmeticOverflow], [ServerCounts, Restarted], (a, e, s) => a.ServerCounter(e), readsOnlyItsArguments: false),
        Typing(ScalarFunctions.PackSent, null, "int", [ArithmeticOverflow], [ServerCounts, Restarted], (a, e, s) => a.ServerCounter(e), readsOnlyItsArguments: false),
        Typing(ScalarFunctions.PacketErrors, null, "int", [ArithmeticOverflow], [ServerCounts, Restarted], (a, e, s) => a.ServerCounter(e), readsOnlyItsArguments: false),
        Typing(ScalarFunctions.TotalErrors, null, "int", [ArithmeticOverflow], [ServerCounts, Restarted], (a, e, s) => a.ServerCounter(e), readsOnlyItsArguments: false),
        Typing(ScalarFunctions.TotalRead, null, "int", [ArithmeticOverflow], [ServerCounts, Restarted], (a, e, s) => a.ServerCounter(e), readsOnlyItsArguments: false),
        Typing(ScalarFunctions.TotalWrite, null, "int", [ArithmeticOverflow], [ServerCounts, Restarted], (a, e, s) => a.ServerCounter(e), readsOnlyItsArguments: false),
        Typing(ScalarFunctions.TimeTicks, null, "int, never null", [], [ServerCounts, Restarted], (a, e, s) => a.Typed(ScalarType.Of(BuiltInType.Int), [], e), readsOnlyItsArguments: false),
        Typing(ScalarFunctions.PublishingServerName, (0, 0), "nvarchar(128)", [SessionState], ["Publishingservername_is_nvarchar_128_the_servers_own_name_outside_replication", Restarted], (a, e, s) => a.Typed(Sysname, [a.SessionStateAt(e, "NULL on a server with no local name")], e), readsOnlyItsArguments: false),
        Typing(ScalarFunctions.GetFilestreamTransactionContext, (0, 0), "not modelled: needs FILESTREAM, which runs only on Windows, not observed", [], ["Get_filestream_transaction_context_is_refused_where_filestream_is_off_as_it_is_on_linux"], (a, e, s) => a.NotModelled(e, "GET_FILESTREAM_TRANSACTION_CONTEXT() is a varbinary(128), but it needs FILESTREAM, which runs only on Windows, so when it is NULL has not been observed."), readsOnlyItsArguments: false),

        // ---- partitions, text pointers and identity columns (Typer.Storage.cs) ----
        Typing(ScalarFunctions.Partition, (1, 1), "int, never null", [], ["Partition_is_an_int_never_null_for_a_null_argument_or_one_that_overflows", StorageLevels], (a, e, s) => a.Partition((PartitionFunctionCall)e, s), readsOnlyItsArguments: false),
        Typing(ScalarFunctions.IdentityColumn, null, "in SELECT … INTO, a column of the type it names, never null", [], ["The_identity_function_makes_a_column_of_the_type_it_names_never_null", "The_identity_function_is_refused_elsewhere_and_of_any_other_type"], (a, e, s) => a.NotModelled(e, "IDENTITY() makes a column only in SELECT … INTO, and only a temporary table's is followed."), readsOnlyItsArguments: false),
        Typing(ScalarFunctions.TextPtr, (1, 1), "varbinary(16), of a table's text, ntext or image column", [OutOfRange], ["Textptr_is_a_varbinary_16_null_for_a_value_never_written_and_not_for_one_changed_to_null", "Textptr_of_a_not_null_column_of_a_linked_server_is_null", StorageLevels], (a, e, s) => a.TextPointer(Call(e), s), readsOnlyItsArguments: false),
        Typing(ScalarFunctions.TextValid, (2, 2), "int, 0 or 1, never null", [], ["Textvalid_is_an_int_of_0_or_1_never_null_for_a_null_name_or_pointer", StorageLevels], (a, e, s) => a.TextValid(Call(e), s), readsOnlyItsArguments: false),

        Typing(ScalarFunctions.CurrentUser, null, "not modelled: a login through a Windows group, not observed", [], [Logins], (a, e, s) => a.NotModelled(e, LoginNotObserved), readsOnlyItsArguments: false),
        Typing(ScalarFunctions.SessionUser, null, "not modelled: a login through a Windows group, not observed", [], [Logins], (a, e, s) => a.NotModelled(e, LoginNotObserved), readsOnlyItsArguments: false),
        Typing(ScalarFunctions.SystemUser, null, "not modelled: a login through a Windows group, not observed", [], [Logins], (a, e, s) => a.NotModelled(e, LoginNotObserved), readsOnlyItsArguments: false),
        Typing(ScalarFunctions.User, null, "not modelled: a login through a Windows group, not observed", [], [Logins], (a, e, s) => a.NotModelled(e, LoginNotObserved), readsOnlyItsArguments: false),
        Typing(ScalarFunctions.SuserId, null, "not modelled: a login through a Windows group, not observed", [], [Logins], (a, e, s) => a.NotModelled(e, LoginNotObserved), readsOnlyItsArguments: false),
        Typing(ScalarFunctions.SuserSid, null, "not modelled: a login through a Windows group, not observed", [], [Logins], (a, e, s) => a.NotModelled(e, LoginNotObserved), readsOnlyItsArguments: false),
        Typing(ScalarFunctions.SuserName, null, "not modelled: a login through a Windows group, not observed", [], [Logins], (a, e, s) => a.NotModelled(e, LoginNotObserved), readsOnlyItsArguments: false),
        OnceAStatement(Typing(ScalarFunctions.SuserSname, null, "not modelled: a login through a Windows group, not observed", [], [Logins], (a, e, s) => a.NotModelled(e, LoginNotObserved), readsOnlyItsArguments: false)),
        Typing(ScalarFunctions.OriginalLogin, null, "not modelled: a login through a Windows group, not observed", [], [Logins], (a, e, s) => a.NotModelled(e, LoginNotObserved), readsOnlyItsArguments: false),
        Typing(ScalarFunctions.ContextInfo, (0, 0), "varbinary(128)", [SessionState], ["Context_info_is_varbinary_128_and_null_until_set_to_a_value_of_some_bytes"], (a, e, s) => a.Typed(new ScalarType(BuiltInType.VarBinary, 128), [a.SessionStateAt(e, "NULL until SET CONTEXT_INFO gives it a value of at least one byte")], e), readsOnlyItsArguments: false),
        Typing(ScalarFunctions.RemServer, null, "nvarchar(128)", [SessionState], ["Remserver_is_nvarchar_128_and_null_without_a_remote_caller"], (a, e, s) => a.Typed(Sysname, [a.SessionStateAt(e, "NULL unless a remote server called the procedure")], e), readsOnlyItsArguments: false),
        Typing(ScalarFunctions.GetAnsiNull, (0, 1), "smallint, 0 or 1, never null without a database's name", [OutOfRange], ["Getansinull_is_a_smallint_of_0_or_1_and_null_only_for_a_database_it_cannot_find"], (a, e, s) => Within(a.GetAnsiNull(Call(e), s), 0, 1, "GETANSINULL"), readsOnlyItsArguments: false),
        Typing(ScalarFunctions.SessionContext, null, "not modelled: sql_variant", [], [Variants], (a, e, s) => a.Variant(e), readsOnlyItsArguments: false),
        Typing(ScalarFunctions.ConnectionProperty, null, "not modelled: sql_variant", [], [Variants], (a, e, s) => a.Variant(e), readsOnlyItsArguments: false),
        Typing(ScalarFunctions.SessionProperty, null, "not modelled: sql_variant", [], [Variants], (a, e, s) => a.Variant(e), readsOnlyItsArguments: false),
        Typing(ScalarFunctions.NewSequentialId, null, "not modelled: refused outside a column's default", [], ["Newsequentialid_is_refused_outside_a_columns_default"], (a, e, s) => a.NotModelled(e, "the server takes NEWSEQUENTIALID only in a uniqueidentifier column's DEFAULT, and refuses a procedure that calls it (302)."), readsOnlyItsArguments: false),

        // ---- cursors, triggers and the identity's properties (Typer.CursorsAndTriggers.cs) ----
        Typing(ScalarFunctions.FetchStatus, null, "int, never null", [], [Fetches, NeverNull, Restarted], (a, e, s) => a.Typed(ScalarType.Of(BuiltInType.Int), [], e), readsOnlyItsArguments: false),
        Typing(ScalarFunctions.CursorRows, null, "int, never null", [], [Fetches, NeverNull, Restarted], (a, e, s) => a.Typed(ScalarType.Of(BuiltInType.Int), [], e), readsOnlyItsArguments: false),
        Typing(ScalarFunctions.CursorStatus, (2, 2), "smallint, -3 to 1, never null", [], ["Cursor_status_is_a_smallint_from_minus_3_to_1_never_null_and_refuses_a_null_argument", NeverNull, Restarted], (a, e, s) => a.CursorStatus(Call(e), s), readsOnlyItsArguments: false),
        Typing(ScalarFunctions.DateFirst, null, "tinyint, 1 to 7, never null", [], ["Datefirst_is_a_tinyint_from_1_to_7_never_null_and_set_datefirst_refuses_others", NeverNull, Restarted], (a, e, s) => Within(a.Typed(ScalarType.Of(BuiltInType.TinyInt), [], e), 1, 7, "@@DATEFIRST"), readsOnlyItsArguments: false),
        Typing(ScalarFunctions.Updated, (1, 1), "not modelled: refused outside a trigger", [], ["Update_of_a_column_is_refused_outside_a_trigger"], (a, e, s) => a.NotModelled(e, "the server takes UPDATE(column) only in a trigger, and refuses a procedure or function that holds it (140)."), readsOnlyItsArguments: false),
        Typing(ScalarFunctions.ColumnsUpdated, (0, 0), "varbinary(4000)", [SessionState], [OutsideTrigger], (a, e, s) => a.Typed(new ScalarType(BuiltInType.VarBinary, 4000), [a.SessionStateAt(e, "NULL outside a DML trigger, even in a procedure or dynamic SQL one runs")], e), readsOnlyItsArguments: false),
        Typing(ScalarFunctions.EventData, (0, 0), "xml", [SessionState], ["Eventdata_is_untyped_xml_and_null_outside_a_ddl_trigger_even_in_a_procedure_one_runs"], (a, e, s) => a.Typed(ScalarType.Of(BuiltInType.Xml), [a.SessionStateAt(e, "NULL outside a DDL trigger, even in a procedure one runs")], e), readsOnlyItsArguments: false),
        Typing(ScalarFunctions.TriggerNestLevel, (0, 3), "int, never null without arguments", [], [Triggered], (a, e, s) => a.TriggerNestLevel(Call(e), s), readsOnlyItsArguments: false),
        Typing(ScalarFunctions.IdentSeed, (1, 1), "numeric(38,0)", [OutOfRange], [IdentityProperties], (a, e, s) => a.IdentityProperty(Call(e), s, "IDENT_SEED"), readsOnlyItsArguments: false),
        Typing(ScalarFunctions.IdentIncr, (1, 1), "numeric(38,0)", [OutOfRange], [IdentityProperties], (a, e, s) => a.IdentityProperty(Call(e), s, "IDENT_INCR"), readsOnlyItsArguments: false),
        Typing(ScalarFunctions.SqlVariantProperty, (2, 2), "not modelled: sql_variant", [], [Variants], (a, e, s) => a.Variant(e)),

        // ---- the catalogue (Typer.Catalogue.cs) ----
        Typing(ScalarFunctions.ObjectId, (1, 2), "int", [OutOfRange], [Lookups, Hidden, CatalogueTypes, CatalogueLevels], (a, e, s) => a.Lookup(Call(e), s, ScalarType.Of(BuiltInType.Int), Looked.Name, Looked.Name), readsOnlyItsArguments: false),
        Typing(ScalarFunctions.ObjectName, (1, 2), "nvarchar(128)", [OutOfRange, ArithmeticOverflow], [Lookups, Hidden, WideIds, CatalogueTypes, CatalogueLevels], (a, e, s) => a.Lookup(Call(e), s, Sysname, Looked.Id, Looked.Id), readsOnlyItsArguments: false),
        Typing(ScalarFunctions.ObjectSchemaName, (1, 2), "nvarchar(128)", [OutOfRange, ArithmeticOverflow], [Lookups, Hidden, WideIds, CatalogueTypes, CatalogueLevels], (a, e, s) => a.Lookup(Call(e), s, Sysname, Looked.Id, Looked.Id), readsOnlyItsArguments: false),
        Typing(ScalarFunctions.SchemaId, (0, 1), "int", [OutOfRange, SessionState], [Lookups, DefaultSchema, CatalogueTypes, CatalogueLevels], (a, e, s) => Call(e).Parameters.Count == 0 ? a.Typed(ScalarType.Of(BuiltInType.Int), [a.SessionStateAt(e, NoDefaultSchema)], e) : a.Lookup(Call(e), s, ScalarType.Of(BuiltInType.Int), Looked.Name), readsOnlyItsArguments: false),
        Typing(ScalarFunctions.SchemaName, (0, 1), "nvarchar(128)", [OutOfRange, ArithmeticOverflow, SessionState], [Lookups, DefaultSchema, WideIds, CatalogueTypes, CatalogueLevels], (a, e, s) => Call(e).Parameters.Count == 0 ? a.Typed(Sysname, [a.SessionStateAt(e, NoDefaultSchema)], e) : a.Lookup(Call(e), s, Sysname, Looked.Id), readsOnlyItsArguments: false),
        Typing(ScalarFunctions.DbId, (0, 1), "smallint, never null without a name", [OutOfRange], [Lookups, Hidden, DefaultSchema, CatalogueTypes, CatalogueLevels], (a, e, s) => Call(e).Parameters.Count == 0 ? a.Typed(ScalarType.Of(BuiltInType.SmallInt), [], e) : a.Lookup(Call(e), s, ScalarType.Of(BuiltInType.SmallInt), Looked.Name), readsOnlyItsArguments: false),
        Typing(ScalarFunctions.OriginalDbName, (0, 0), "nvarchar(128), never null", [], ["Original_db_name_is_the_database_a_login_named_or_empty_and_never_null", NeverNull, Restarted, CatalogueTypes, CatalogueLevels], (a, e, s) => a.Typed(Sysname, [], e), readsOnlyItsArguments: false),
        Typing(ScalarFunctions.TypeId, (1, 1), "int", [OutOfRange], [Lookups, Hidden, CatalogueTypes, CatalogueLevels], (a, e, s) => a.Lookup(Call(e), s, ScalarType.Of(BuiltInType.Int), Looked.Name), readsOnlyItsArguments: false),
        Typing(ScalarFunctions.TypeName, (1, 1), "nvarchar(128)", [OutOfRange, ArithmeticOverflow], [Lookups, Hidden, WideIds, CatalogueTypes, CatalogueLevels], (a, e, s) => a.Lookup(Call(e), s, Sysname, Looked.Id), readsOnlyItsArguments: false),
        Typing(ScalarFunctions.ColName, (2, 2), "nvarchar(128)", [OutOfRange, ArithmeticOverflow], [Lookups, Hidden, WideIds, CatalogueTypes, CatalogueLevels], (a, e, s) => a.Lookup(Call(e), s, Sysname, Looked.Id, Looked.Id), readsOnlyItsArguments: false),
        Typing(ScalarFunctions.ColLength, (2, 2), "smallint", [OutOfRange], [Lookups, Hidden, "Col_length_is_a_smallint_of_a_columns_bytes_and_minus_1_for_max_and_xml", CatalogueTypes, CatalogueLevels], (a, e, s) => a.Lookup(Call(e), s, ScalarType.Of(BuiltInType.SmallInt), Looked.Name, Looked.Name), readsOnlyItsArguments: false),
        Typing(ScalarFunctions.IndexCol, (3, 3), "nvarchar(128)", [OutOfRange, ArithmeticOverflow], [Lookups, Hidden, WideIds, CatalogueTypes, CatalogueLevels], (a, e, s) => a.Lookup(Call(e), s, Sysname, Looked.Name, Looked.Id, Looked.Id), readsOnlyItsArguments: false),
        Typing(ScalarFunctions.DatabasePrincipalId, (0, 1), "int, of a name; not modelled without one: a login through a Windows group, not observed", [OutOfRange], [Lookups, CatalogueTypes, CatalogueLevels], (a, e, s) => Call(e).Parameters.Count == 0 ? a.NotModelled(e, LoginNotObserved) : a.Lookup(Call(e), s, ScalarType.Of(BuiltInType.Int), Looked.Name), readsOnlyItsArguments: false),
        Typing(ScalarFunctions.ObjectDefinition, (1, 1), "nvarchar(max)", [OutOfRange, ArithmeticOverflow], [Lookups, Hidden, WideIds, "Object_definition_is_nvarchar_max_and_null_for_a_table_an_encrypted_module_or_one_the_caller_cannot_see", CatalogueTypes, CatalogueLevels], (a, e, s) => a.Lookup(Call(e), s, new ScalarType(BuiltInType.NVarChar, -1), DefinitionHidden, Looked.Id), readsOnlyItsArguments: false),
        Typing(ScalarFunctions.StatsDate, (2, 2), "not modelled: NULL for statistics never updated, a state of the database", [], ["Stats_date_is_datetime_and_null_for_statistics_never_updated", CatalogueTypes, CatalogueLevels], (a, e, s) => a.NotModelled(e, "STATS_DATE is datetime, but NULL for statistics never updated, a state of the database that no null reason names yet."), readsOnlyItsArguments: false),
        Typing(ScalarFunctions.FileId, (1, 1), "smallint", [OutOfRange], [Lookups, CatalogueTypes, CatalogueLevels], (a, e, s) => a.Lookup(Call(e), s, ScalarType.Of(BuiltInType.SmallInt), Looked.Name), readsOnlyItsArguments: false),
        Typing(ScalarFunctions.FileIdExtended, (1, 1), "int", [OutOfRange], [Lookups, CatalogueTypes, CatalogueLevels], (a, e, s) => a.Lookup(Call(e), s, ScalarType.Of(BuiltInType.Int), Looked.Name), readsOnlyItsArguments: false),
        Typing(ScalarFunctions.FileName, (1, 1), "nvarchar(128)", [OutOfRange, ArithmeticOverflow], [Lookups, WideIds, CatalogueTypes, CatalogueLevels], (a, e, s) => a.Lookup(Call(e), s, Sysname, Looked.Id), readsOnlyItsArguments: false),
        Typing(ScalarFunctions.FileGroupId, (1, 1), "smallint", [OutOfRange], [Lookups, CatalogueTypes, CatalogueLevels], (a, e, s) => a.Lookup(Call(e), s, ScalarType.Of(BuiltInType.SmallInt), Looked.Name), readsOnlyItsArguments: false),
        Typing(ScalarFunctions.FileGroupName, (1, 1), "nvarchar(128)", [OutOfRange, ArithmeticOverflow], [Lookups, WideIds, CatalogueTypes, CatalogueLevels], (a, e, s) => a.Lookup(Call(e), s, Sysname, Looked.SmallId), readsOnlyItsArguments: false),
        Typing(ScalarFunctions.FileProperty, (2, 2), "int", [OutOfRange], [Properties, CatalogueTypes, CatalogueLevels], (a, e, s) => a.Lookup(Call(e), s, ScalarType.Of(BuiltInType.Int), Looked.Name, Looked.Name), readsOnlyItsArguments: false),
        Typing(ScalarFunctions.FileGroupProperty, (2, 2), "int", [OutOfRange], [Properties, CatalogueTypes, CatalogueLevels], (a, e, s) => a.Lookup(Call(e), s, ScalarType.Of(BuiltInType.Int), Looked.Name, Looked.Name), readsOnlyItsArguments: false),
        Typing(ScalarFunctions.AppLockMode, (3, 3), "nvarchar(32), never null", [], [AppLocks, CatalogueTypes, CatalogueLevels], (a, e, s) => a.AppLock(Call(e), s, new ScalarType(BuiltInType.NVarChar, 32)), readsOnlyItsArguments: false),
        Typing(ScalarFunctions.AppLockTest, (4, 4), "int, never null", [], [AppLocks, CatalogueTypes, CatalogueLevels], (a, e, s) => a.AppLock(Call(e), s, ScalarType.Of(BuiltInType.Int)), readsOnlyItsArguments: false),
        Typing(ScalarFunctions.ObjectProperty, (2, 2), "int", [OutOfRange, ArithmeticOverflow], [Properties, Hidden, WideIds, CatalogueTypes, CatalogueLevels], (a, e, s) => a.Lookup(Call(e), s, ScalarType.Of(BuiltInType.Int), Looked.Id, Looked.Name), readsOnlyItsArguments: false),
        Typing(ScalarFunctions.ColumnProperty, (3, 3), "int", [OutOfRange, ArithmeticOverflow], [Properties, Hidden, WideIds, CatalogueTypes, CatalogueLevels], (a, e, s) => a.Lookup(Call(e), s, ScalarType.Of(BuiltInType.Int), Looked.Id, Looked.Name, Looked.Name), readsOnlyItsArguments: false),
        Typing(ScalarFunctions.TypeProperty, (2, 2), "int", [OutOfRange], [Properties, Hidden, CatalogueTypes, CatalogueLevels], (a, e, s) => a.Lookup(Call(e), s, ScalarType.Of(BuiltInType.Int), Looked.Name, Looked.Name), readsOnlyItsArguments: false),
        Typing(ScalarFunctions.IndexProperty, (3, 3), "int", [OutOfRange, ArithmeticOverflow], [Properties, Hidden, WideIds, CatalogueTypes, CatalogueLevels], (a, e, s) => a.Lookup(Call(e), s, ScalarType.Of(BuiltInType.Int), Looked.Id, Looked.Name, Looked.Name), readsOnlyItsArguments: false),
        Typing(ScalarFunctions.IndexKeyProperty, (4, 4), "int", [OutOfRange, ArithmeticOverflow], [Properties, Hidden, WideIds, CatalogueTypes, CatalogueLevels], (a, e, s) => a.Lookup(Call(e), s, ScalarType.Of(BuiltInType.Int), Looked.Id, Looked.Id, Looked.SmallId, Looked.Name), readsOnlyItsArguments: false),
        Typing(ScalarFunctions.FullTextCatalogProperty, null, "not modelled: not observed on a server with full-text search", [], [CatalogueTypes], (a, e, s) => a.NotModelled(e, FullTextNotObserved), readsOnlyItsArguments: false),
        Typing(ScalarFunctions.FullTextServiceProperty, null, "not modelled: not observed on a server with full-text search", [], [CatalogueTypes], (a, e, s) => a.NotModelled(e, FullTextNotObserved), readsOnlyItsArguments: false),
        Typing(ScalarFunctions.ObjectPropertyExtended, null, "not modelled: sql_variant", [], [CatalogueTypes], (a, e, s) => a.Variant(e), readsOnlyItsArguments: false),
        Typing(ScalarFunctions.DatabasePropertyExtended, null, "not modelled: sql_variant", [], [CatalogueTypes], (a, e, s) => a.Variant(e), readsOnlyItsArguments: false),
        Typing(ScalarFunctions.ServerProperty, null, "not modelled: sql_variant", [], [CatalogueTypes], (a, e, s) => a.Variant(e), readsOnlyItsArguments: false),
        Typing(ScalarFunctions.AssemblyProperty, null, "not modelled: sql_variant", [], [CatalogueTypes], (a, e, s) => a.Variant(e), readsOnlyItsArguments: false),

        // ---- security (Typer.Security.cs; the checks are typed as the catalogue's lookups are) ----
        Typing(ScalarFunctions.IsMember, (1, 1), "int", [OutOfRange], [Checks, ChecksHidden, SecurityTypes, SecurityLevels], (a, e, s) => a.Lookup(Call(e), s, ScalarType.Of(BuiltInType.Int), "NULL for a group or role that doesn't resolve", Looked.Name), readsOnlyItsArguments: false),
        Typing(ScalarFunctions.IsRoleMember, (1, 2), "int", [OutOfRange], [Checks, ChecksHidden, SecurityTypes, SecurityLevels], (a, e, s) => a.Lookup(Call(e), s, ScalarType.Of(BuiltInType.Int), "NULL for a role or principal that doesn't resolve, or a membership the caller can't see", Looked.Name, Looked.Name), readsOnlyItsArguments: false),
        Typing(ScalarFunctions.IsSrvRoleMember, (1, 2), "int", [OutOfRange], [Checks, ChecksHidden, SecurityTypes, SecurityLevels], (a, e, s) => a.Lookup(Call(e), s, ScalarType.Of(BuiltInType.Int), "NULL for a server role or login that doesn't resolve", Looked.Name, Looked.Name), readsOnlyItsArguments: false),
        Typing(ScalarFunctions.HasPermsByName, (3, 5), "int", [OutOfRange], [Checks, ChecksHidden, BareNull, SecurityTypes, SecurityLevels], (a, e, s) => a.Lookup(Call(e), s, ScalarType.Of(BuiltInType.Int), "NULL for a class or permission that doesn't resolve, or a column without its class", Looked.Name, Looked.Name, Looked.Name, Looked.Name, Looked.Name), readsOnlyItsArguments: false),
        Typing(ScalarFunctions.HasDbAccess, (1, 1), "int", [OutOfRange], [Checks, ChecksHidden, SecurityTypes, SecurityLevels], (a, e, s) => a.Lookup(Call(e), s, ScalarType.Of(BuiltInType.Int), "NULL for a database that doesn't resolve", Looked.Name), readsOnlyItsArguments: false),
        Typing(ScalarFunctions.Permissions, (0, 2), "int, of an id; not modelled without one: a login through a Windows group, not observed", [OutOfRange, ArithmeticOverflow], [Checks, ChecksHidden, WideIds, SecurityTypes, SecurityLevels], (a, e, s) => Call(e).Parameters.Count == 0 ? a.NotModelled(e, LoginNotObserved) : a.Lookup(Call(e), s, ScalarType.Of(BuiltInType.Int), Looked.Id, Looked.Name), readsOnlyItsArguments: false),
        Typing(ScalarFunctions.UserId, (0, 1), "smallint, of a name; not modelled without one: a login through a Windows group, not observed", [OutOfRange], [Checks, ChecksHidden, SecurityTypes, SecurityLevels], (a, e, s) => Call(e).Parameters.Count == 0 ? a.NotModelled(e, LoginNotObserved) : a.Lookup(Call(e), s, ScalarType.Of(BuiltInType.SmallInt), Looked.Name), readsOnlyItsArguments: false),
        Typing(ScalarFunctions.PwdEncrypt, (1, 1), "varbinary(128)", [], ["Pwdencrypt_is_varbinary_128_and_null_only_for_a_null_password", SecurityTypes, SecurityLevels], (a, e, s) => a.PasswordHash(Call(e), s), readsOnlyItsArguments: false),
        Typing(ScalarFunctions.PwdCompare, (2, 3), "int, NULL only for a NULL password or hash", [], ["Pwdcompare_is_int_and_null_only_for_a_null_password_or_hash", SecurityTypes, SecurityLevels], (a, e, s) => a.PasswordMatches(Call(e), s)),
        Typing(ScalarFunctions.LoginProperty, null, "not modelled: sql_variant", [], [SecurityTypes], (a, e, s) => a.Variant(e), readsOnlyItsArguments: false),

        // ---- cryptographic (Typer.Cryptographic.cs; a key or certificate named is looked up as a catalogue lookup is, decision 0174,
        // and a key used may not be usable, decision 0193) ----
        Typing(ScalarFunctions.KeyId, (1, 1), "int", [OutOfRange], [KeyLookups, KeysHidden, CryptoTypes, CryptoLevels, CryptoRefusals], (a, e, s) => a.Cryptographic(Call(e), s, ScalarType.Of(BuiltInType.Int), [new(Keyed.Name)], a.OutOfRangeWhen(e, NoKey)), readsOnlyItsArguments: false),
        Typing(ScalarFunctions.KeyGuid, (1, 1), "uniqueidentifier", [OutOfRange], [KeyLookups, KeysHidden, CryptoTypes, CryptoLevels, CryptoRefusals], (a, e, s) => a.Cryptographic(Call(e), s, ScalarType.Of(BuiltInType.UniqueIdentifier), [new(Keyed.Name)], a.OutOfRangeWhen(e, NoKey)), readsOnlyItsArguments: false),
        Typing(ScalarFunctions.KeyName, (1, 1), "nvarchar(4000)", [OutOfRange], [KeyLookups, KeysHidden, KeyNotOpen, CryptoTypes, CryptoLevels, CryptoRefusals], (a, e, s) => a.Cryptographic(Call(e), s, new ScalarType(BuiltInType.NVarChar, 4000), [new(Keyed.CipherOrGuid)], a.OutOfRangeWhen(e, "NULL for bytes that are no key's ciphertext, a GUID of no key, or a key the caller can't see")), readsOnlyItsArguments: false),
        Typing(ScalarFunctions.CertId, (1, 1), "int", [OutOfRange], [KeyLookups, KeysHidden, CryptoTypes, CryptoLevels, CryptoRefusals], (a, e, s) => a.Cryptographic(Call(e), s, ScalarType.Of(BuiltInType.Int), [new(Keyed.Name)], a.OutOfRangeWhen(e, "NULL for a certificate name that resolves to nothing the caller can see")), readsOnlyItsArguments: false),
        Typing(ScalarFunctions.AsymmetricKeyId, (1, 1), "int", [OutOfRange], [KeyLookups, KeysHidden, CryptoTypes, CryptoLevels, CryptoRefusals], (a, e, s) => a.Cryptographic(Call(e), s, ScalarType.Of(BuiltInType.Int), [new(Keyed.Name)], a.OutOfRangeWhen(e, "NULL for an asymmetric key name that resolves to nothing the caller can see")), readsOnlyItsArguments: false),
        Typing(ScalarFunctions.CertProperty, null, "not modelled: sql_variant", [], [CryptoTypes], (a, e, s) => a.Variant(e), readsOnlyItsArguments: false),
        Typing(ScalarFunctions.AsymmetricKeyProperty, null, "not modelled: sql_variant", [], [CryptoTypes], (a, e, s) => a.Variant(e), readsOnlyItsArguments: false),
        Typing(ScalarFunctions.SymmetricKeyProperty, null, "not modelled: sql_variant", [], [CryptoTypes], (a, e, s) => a.Variant(e), readsOnlyItsArguments: false),
        Typing(ScalarFunctions.CertEncoded, (1, 1), "varbinary(8000)", [OutOfRange], [KeyLookups, KeysHidden, CryptoTypes, CryptoLevels, CryptoRefusals], (a, e, s) => a.Cryptographic(Call(e), s, Cipher, [new(Keyed.Int)], a.OutOfRangeWhen(e, NoCertificate)), readsOnlyItsArguments: false),
        Typing(ScalarFunctions.CertPrivateKey, (2, 3), "varbinary(8000)", [OutOfRange, KeyUnusable], [KeyLookups, KeysHidden, CryptoTypes, CryptoLevels, CryptoRefusals], (a, e, s) => a.Cryptographic(Call(e), s, Cipher, [new(Keyed.Int), new(Keyed.Name), KeyedArgument.Optional(Keyed.Name, bareNull: true)], a.OutOfRangeWhen(e, NoCertificate), a.Unusable(e, PasswordNotFitting)), readsOnlyItsArguments: false),
        Typing(ScalarFunctions.EncryptByKey, (2, 4), "varbinary(8000), whatever the text's length", [OutOfRange, KeyUnusable], [KeyNotOpen, TooLong, NotFitting, KeyLookups, KeysHidden, CryptoTypes, CryptoLevels, CryptoRefusals], (a, e, s) => a.Cryptographic(Call(e), s, Cipher, [new(Keyed.Guid), new(Keyed.Bytes), KeyedArgument.Optional(Keyed.Int), KeyedArgument.Optional(Keyed.Bytes, bareNull: true)], a.OutOfRangeWhen(e, "NULL for a GUID of no key the caller can see, or a text whose ciphertext would pass 8,000 bytes"), a.Unusable(e, KeyClosed)), readsOnlyItsArguments: false),
        Typing(ScalarFunctions.DecryptByKey, (1, 3), "varbinary(8000)", [KeyUnusable], [KeyNotOpen, NotFitting, KeysHidden, CryptoTypes, CryptoLevels, CryptoRefusals], (a, e, s) => a.Cryptographic(Call(e), s, Cipher, [new(Keyed.Bytes), new(Keyed.Int), new(Keyed.Bytes, BareNull: true)], a.Unusable(e, "NULL when the key the bytes name isn't open in the session, or for bytes that aren't its ciphertext, or an authenticator that doesn't fit them")), readsOnlyItsArguments: false),
        Typing(ScalarFunctions.EncryptByPassPhrase, (2, 4), "varbinary(8000), whatever the text's length", [OutOfRange], [TooLong, NotFitting, CryptoTypes, CryptoLevels, CryptoRefusals], (a, e, s) => a.Cryptographic(Call(e), s, Cipher, [new(Keyed.Bytes), new(Keyed.Bytes), KeyedArgument.Optional(Keyed.Int), KeyedArgument.Optional(Keyed.Bytes, bareNull: true)], a.OutOfRangeWhen(e, TextTooLong)), readsOnlyItsArguments: false),
        Typing(ScalarFunctions.DecryptByPassPhrase, (2, 4), "varbinary(8000)", [KeyUnusable], [NotFitting, CryptoTypes, CryptoLevels, CryptoRefusals], (a, e, s) => a.Cryptographic(Call(e), s, Cipher, [new(Keyed.Bytes), new(Keyed.Bytes), new(Keyed.Int), new(Keyed.Bytes, BareNull: true)], a.Unusable(e, "NULL for a wrong passphrase, bytes that aren't its ciphertext, or an authenticator that doesn't fit them")), readsOnlyItsArguments: false),
        Typing(ScalarFunctions.EncryptByAsymmetricKey, (2, 2), "varbinary(8000), whatever the text's length", [OutOfRange], [TooLong, KeyLookups, KeysHidden, CryptoTypes, CryptoLevels, CryptoRefusals], (a, e, s) => a.Cryptographic(Call(e), s, Cipher, [new(Keyed.Int), new(Keyed.Bytes)], a.OutOfRangeWhen(e, "NULL for an asymmetric key id that resolves to nothing the caller can see, or a text too long for the key")), readsOnlyItsArguments: false),
        Typing(ScalarFunctions.DecryptByAsymmetricKey, (2, 3), "varbinary(8000)", [OutOfRange, KeyUnusable], [NotFitting, OtherKeyAt160, KeysHidden, CryptoTypes, CryptoLevels, CryptoRefusals], (a, e, s) => a.Cryptographic(Call(e), s, Cipher, [new(Keyed.Int), new(Keyed.Bytes), KeyedArgument.Optional(Keyed.Password, bareNull: true)], a.OutOfRangeWhen(e, "NULL for an asymmetric key id that resolves to nothing the caller can see"), a.Unusable(e, BytesNotFitting + ", or a missing password to the private key (a wrong one is an error, 15466)")), readsOnlyItsArguments: false),
        Typing(ScalarFunctions.EncryptByCert, (2, 2), "varbinary(8000), whatever the text's length", [OutOfRange], [TooLong, KeyLookups, KeysHidden, CryptoTypes, CryptoLevels, CryptoRefusals], (a, e, s) => a.Cryptographic(Call(e), s, Cipher, [new(Keyed.Int), new(Keyed.Bytes)], a.OutOfRangeWhen(e, "NULL for a certificate id that resolves to nothing the caller can see, or a text too long for its key")), readsOnlyItsArguments: false),
        Typing(ScalarFunctions.DecryptByCert, (2, 3), "varbinary(8000)", [OutOfRange, KeyUnusable], [NotFitting, OtherKeyAt160, KeysHidden, CryptoTypes, CryptoLevels, CryptoRefusals], (a, e, s) => a.Cryptographic(Call(e), s, Cipher, [new(Keyed.Int), new(Keyed.Bytes), KeyedArgument.Optional(Keyed.Password, bareNull: true)], a.OutOfRangeWhen(e, NoCertificate), a.Unusable(e, BytesNotFitting + ", or a password that doesn't open the private key")), readsOnlyItsArguments: false),
        Typing(ScalarFunctions.DecryptByKeyAutoCert, (3, 5), "varbinary(8000)", [OutOfRange, KeyUnusable], [NotFitting, KeysHidden, CryptoTypes, CryptoLevels, CryptoRefusals], (a, e, s) => a.Cryptographic(Call(e), s, Cipher, [new(Keyed.Int), KeyedArgument.Optional(Keyed.Password, bareNull: true), new(Keyed.Bytes), new(Keyed.Int), new(Keyed.Bytes, BareNull: true)], a.OutOfRangeWhen(e, NoCertificate), a.Unusable(e, BytesNotFitting + ", or a key the certificate doesn't open")), readsOnlyItsArguments: false),
        Typing(ScalarFunctions.DecryptByKeyAutoAsymmetricKey, (3, 5), "varbinary(8000)", [OutOfRange, KeyUnusable], [NotFitting, KeysHidden, CryptoTypes, CryptoLevels, CryptoRefusals], (a, e, s) => a.Cryptographic(Call(e), s, Cipher, [new(Keyed.Int), KeyedArgument.Optional(Keyed.Password, bareNull: true), new(Keyed.Bytes), new(Keyed.Int), new(Keyed.Bytes, BareNull: true)], a.OutOfRangeWhen(e, "NULL for an asymmetric key id that resolves to nothing the caller can see"), a.Unusable(e, BytesNotFitting + ", or a key the asymmetric key doesn't open")), readsOnlyItsArguments: false),
        Typing(ScalarFunctions.SignByCert, (2, 3), "varbinary(8000)", [OutOfRange, KeyUnusable], [Signing, KeysHidden, CryptoTypes, CryptoLevels, CryptoRefusals], (a, e, s) => a.Cryptographic(Call(e), s, Cipher, [new(Keyed.Int), new(Keyed.Bytes), KeyedArgument.Optional(Keyed.Password, bareNull: true)], a.OutOfRangeWhen(e, NoCertificate), a.Unusable(e, PasswordNotFitting)), readsOnlyItsArguments: false),
        Typing(ScalarFunctions.SignByAsymmetricKey, (2, 3), "varbinary(8000)", [OutOfRange, KeyUnusable], [Signing, KeysHidden, CryptoTypes, CryptoLevels, CryptoRefusals], (a, e, s) => a.Cryptographic(Call(e), s, Cipher, [new(Keyed.Int), new(Keyed.Bytes), KeyedArgument.Optional(Keyed.Password, bareNull: true)], a.OutOfRangeWhen(e, "NULL for an asymmetric key id that resolves to nothing the caller can see"), a.Unusable(e, AsymmetricPasswordMissing)), readsOnlyItsArguments: false),
        Typing(ScalarFunctions.VerifySignedByCert, (3, 3), "int, NULL only for a NULL certificate id", [], [Verifying, KeysHidden, CryptoTypes, CryptoLevels, CryptoRefusals], (a, e, s) => a.Cryptographic(Call(e), s, ScalarType.Of(BuiltInType.Int), [new(Keyed.Int), KeyedArgument.Optional(Keyed.Bytes), KeyedArgument.Optional(Keyed.VarBinary)]), readsOnlyItsArguments: false),
        Typing(ScalarFunctions.VerifySignedByAsymmetricKey, (3, 3), "int, NULL only for a NULL asymmetric key id", [], [Verifying, KeysHidden, CryptoTypes, CryptoLevels, CryptoRefusals], (a, e, s) => a.Cryptographic(Call(e), s, ScalarType.Of(BuiltInType.Int), [new(Keyed.Int), KeyedArgument.Optional(Keyed.Bytes), KeyedArgument.Optional(Keyed.VarBinary)]), readsOnlyItsArguments: false),
        Typing(ScalarFunctions.IsObjectSigned, (4, 4), "int", [OutOfRange], ["Is_objectsigned_is_null_for_an_object_not_signed_by_that_thumbprint_and_for_any_null_argument", KeysHidden, CryptoTypes, CryptoLevels, CryptoRefusals], (a, e, s) => a.Cryptographic(Call(e), s, ScalarType.Of(BuiltInType.Int), [new(Keyed.Name), new(Keyed.Int), new(Keyed.Name), new(Keyed.VarBinary)], a.OutOfRangeWhen(e, "NULL for an object not signed by that thumbprint's key, a class or kind it doesn't know, or an object the caller can't see")), readsOnlyItsArguments: false),
        Typing(ScalarFunctions.CryptGenRandom, (1, 2), "varbinary(8000); exactly n bytes and never null for a literal n from 1 to 8,000 without a seed", [OutOfRange], ["Crypt_gen_random_is_exactly_its_length_from_1_to_8000_and_null_outside_it_or_for_a_seed_shorter_than_it", CryptoTypes, CryptoLevels, CryptoRefusals], (a, e, s) => a.RandomBytes(Call(e), s), readsOnlyItsArguments: false),

        // ---- rowsets, typed by the relation readers ----
        Typing(RowsetFunctions.GenerateSeries, (2, 3), "one column, value, of its arguments' type, never null", [], ["Generate_series_gives_value_of_its_arguments_type_never_null_and_no_rows_for_a_null_argument"], null, readsOnlyItsArguments: false, needs: FoundFrom(RowsetFunctions.GenerateSeries)),
        Typing(RowsetFunctions.StringSplit, (2, 3), "value, of the string's type varying, never null; ordinal, a bigint from 1, with the literal 1", [], ["String_split_gives_value_of_its_strings_type_varying_never_null_and_ordinal_only_when_asked", "String_split_needs_compatibility_level_130_and_has_its_ordinal_from_there"], null, readsOnlyItsArguments: false, needs: FoundFrom(RowsetFunctions.StringSplit)),
        Typing(RowsetFunctions.OpenXml, (2, 3), "its WITH columns as declared, each NULL where its path finds nothing; without WITH, the edge table, not modelled", [], ["Openxml_with_columns_are_their_declared_types_converted_as_cast_converts_text", "Openxml_with_a_table_s_name_is_null_where_its_path_finds_nothing_whatever_the_table_declares", "Openxml_without_with_is_the_edge_table"], null, readsOnlyItsArguments: false),
        Typing(RowsetFunctions.AiGenerateChunks, null, "chunk, of the source's string type varying; chunk_order and chunk_offset bigint, chunk_length int; none ever null", [], ["Ai_generate_chunks_gives_chunks_of_its_sources_type_never_null_and_no_rows_for_a_null_or_empty_source", "Ai_generate_chunks_refuses_a_source_that_is_not_a_string", "Ai_generate_chunks_needs_compatibility_level_170"], null, readsOnlyItsArguments: false, needs: new(170, "102", WhenRun: false)),
        Typing(RowsetFunctions.RegexpMatches, (2, 3), "match_id, a bigint from 1; start_position and end_position, each an int; match_value, of the string's type; substring_matches, json; each never null", [], [RegexpTables, RegexpTableNumbers, RegexpTableRefusals, RegexpTableLevels], null, readsOnlyItsArguments: false, needs: FoundFrom(RowsetFunctions.RegexpMatches)),
        Typing(RowsetFunctions.RegexpSplitToTable, (2, 3), "value, of the string's type; ordinal, a bigint from 1; each never null", [], [RegexpTables, RegexpTableNumbers, RegexpTableRefusals, RegexpTableLevels], null, readsOnlyItsArguments: false, needs: FoundFrom(RowsetFunctions.RegexpSplitToTable)),
        Typing(RowsetFunctions.FnMyPermissions, (2, 2), "entity_name and subentity_name, each an nvarchar(128); permission_name, an nvarchar(60); each never null", [], [PermissionColumns, MyPermissions, BareRowsets, RowsetLevels], null, readsOnlyItsArguments: false),
        Typing(RowsetFunctions.FnBuiltinPermissions, (1, 1), "class_desc, permission_name, covering_permission_name, parent_class_desc and parent_covering_permission_name, each an nvarchar(60); type, a varchar(4); each never null", [], [PermissionColumns, BuiltinPermissions, BareRowsets, RowsetLevels], null, readsOnlyItsArguments: false),
        Typing(RowsetFunctions.FnGetAuditFile, null, "not modelled: its columns and their types depend on the version of SQL Server, which a project doesn't record", [], ["Fn_get_audit_file_gives_the_columns_of_the_servers_version_whatever_the_level", BareRowsets, RowsetLevels], null, readsOnlyItsArguments: false),
        Typing(RowsetFunctions.FnVirtualFileStats, (2, 2), "DbId and FileId, each a smallint; TimeStamp, NumberReads, BytesRead, IoStallReadMS, NumberWrites, BytesWritten, IoStallWriteMS, IoStallMS and BytesOnDisk, each a bigint; FileHandle, a varbinary(8); each never null", [], ["Fn_virtualfilestats_gives_twelve_columns_never_null_for_every_kind_of_file_it_has_a_row_for", "Fn_virtualfilestats_is_the_servers_own_without_a_schema_and_is_there_at_every_compatibility_level"], null, readsOnlyItsArguments: false),
        Typing(RowsetFunctions.OpenJson, null, "its WITH columns as declared, or key, value and type", [], ["Openjson_with_over_json_built_here_converts_its_own_types_exactly_and_cuts_strings_short", "Openjson_without_with_over_json_built_here_gives_its_keys_and_their_types"], null, readsOnlyItsArguments: false, needs: FoundFrom(RowsetFunctions.OpenJson)),
    ];

    private static readonly FrozenDictionary<BuiltInFunction, FunctionTyping> TypingByFunction = FunctionTable.ToFrozenDictionary(t => t.Function);

    /// <summary>
    /// Every construct some compatibility level lacks, as SQL writes it, with the least level that has it: the functions' rows, the
    /// form of <c>OPENJSON</c> with <c>WITH</c>, the clauses of a call, a named window and the graph path aggregates. The differential
    /// test Each_construct_the_level_table_names_is_refused_below_its_level_and_taken_from_it holds each to the server.
    /// </summary>
    internal static ImmutableArray<(string Construct, LevelNeeded Needs)> LevelTable { get; } =
    [
        .. Needing(FunctionTable, t => t.Function.Name.ToUpperInvariant(), t => t.Needs),
        ("OPENJSON WITH", OpenJsonWithNeeds),
        .. Needing(CallClauses.All, e => e.Written, e => e.Needs),
        ("OVER w", NamedWindowNeeds),
        ("WITHIN GROUP (GRAPH PATH)", PathNeeds(null)),
        ("LAST_VALUE WITHIN GROUP (GRAPH PATH)", PathNeeds(WindowFunctions.LastValue)),
    ];

    /// <summary>The rows some level lacks, each by its name and the level it needs.</summary>
    private static IEnumerable<(string Construct, LevelNeeded Needs)> Needing<T>(
        IEnumerable<T> rows, Func<T, string> construct, Func<T, LevelNeeded?> needs)
    {
        foreach (var row in rows)
        {
            if (needs(row) is { } needed)
            {
                yield return (construct(row), needed);
            }
        }
    }

    /// <summary>
    /// The row of the built-in function an expression calls: a call without a schema by its name and form (with OVER a window
    /// function, else an aggregate or a scalar function), or the syntax ScriptDom gives a function of its own. Null for anything
    /// else, for a function the catalogue lacks, and for a call by a name in brackets or quotes, which is none to SQL Server (102; observed:
    /// <c>A_built_in_functions_name_in_brackets_or_quotes_is_refused</c>) and which ScriptDom reads without the syntax of its own.
    /// </summary>
    internal static FunctionTyping? TypingOf(ScalarExpression expression)
    {
        var function = expression switch
        {
            FunctionCall { CallTarget: null, FunctionName.QuoteType: not QuoteType.NotQuoted } => null,

            // Syntax of its own, as the arms below it are.
            AIGenerateEmbeddingsFunctionCall => ScalarFunctions.AiGenerateEmbeddings,
            FunctionCall { CallTarget: null, OverClause: not null } call => F.Named(call.FunctionName.Value, FunctionForm.Window),
            FunctionCall { CallTarget: null } call =>
                F.Named(call.FunctionName.Value, FunctionForm.Aggregate) ?? F.Named(call.FunctionName.Value, FunctionForm.Scalar),
            LeftFunctionCall => ScalarFunctions.Left,
            RightFunctionCall => ScalarFunctions.Right,
            ParameterlessCall { ParameterlessCallType: ParameterlessCallType.CurrentTimestamp } => ScalarFunctions.CurrentTimestamp,
            ParameterlessCall { ParameterlessCallType: ParameterlessCallType.CurrentDate } => ScalarFunctions.CurrentDate,
            ParameterlessCall { ParameterlessCallType: ParameterlessCallType.CurrentUser } => ScalarFunctions.CurrentUser,
            ParameterlessCall { ParameterlessCallType: ParameterlessCallType.SessionUser } => ScalarFunctions.SessionUser,
            ParameterlessCall { ParameterlessCallType: ParameterlessCallType.SystemUser } => ScalarFunctions.SystemUser,
            ParameterlessCall { ParameterlessCallType: ParameterlessCallType.User } => ScalarFunctions.User,
            GlobalVariableExpression global => F.Named(global.Name, FunctionForm.Scalar),
            NextValueForExpression => ScalarFunctions.NextValueFor,
            PartitionFunctionCall => ScalarFunctions.Partition,
            IdentityFunctionCall => ScalarFunctions.IdentityColumn,
            AtTimeZoneCall => ScalarFunctions.AtTimeZone,
            CastCall => ScalarFunctions.Cast,
            ConvertCall => ScalarFunctions.Convert,
            TryCastCall => ScalarFunctions.TryCast,
            TryConvertCall => ScalarFunctions.TryConvert,
            ParseCall => ScalarFunctions.Parse,
            TryParseCall => ScalarFunctions.TryParse,
            CoalesceExpression => ScalarFunctions.Coalesce,
            NullIfExpression => ScalarFunctions.NullIf,
            IIfCall => ScalarFunctions.Iif,
            _ => null,
        };
        return function is null ? null : TypingByFunction[function];
    }

    /// <summary>
    /// A call of a built-in function, typed by its row (<see cref="TypingOf"/>): a clause the row doesn't read is not modelled,
    /// and a number of arguments it doesn't read gives what the row says of other forms. Null when the expression calls no
    /// function the table holds; a call with OVER of one it lacks is a window function not modelled.
    /// </summary>
    private Value? Function(ScalarExpression expression, ReadScope scope)
    {
        if (expression is FunctionCall { CallTarget: null, FunctionName: { QuoteType: not QuoteType.NotQuoted } name })
            return NotModelled(expression, $"SQL Server refuses a call by a name in brackets or quotes without a schema (error 102); write {name.Value} without them.");

        // Over a path's steps, a rule of its own reads every function the server takes so (Typer.ShortestPath.cs).
        if (expression is FunctionCall { CallTarget: null } path && IsGraphPathAggregate(path))
            return PathAggregate(path, scope);

        // COUNT and its kin never type their argument, which may still be a FOR PATH table's column the server refuses there.
        if (expression is FunctionCall { CallTarget: null } reading && OffPathArgument(reading, scope) is { } refused)
            return refused;
        if (TypingOf(expression) is not { Type: { } type } typing)
        {
            return expression is FunctionCall { CallTarget: null, OverClause: not null } window ? WindowNotModelled(window) : null;
        }

        // At a level known to lack the function or a clause of the call, the statement is an error (decision 0231).
        var named = typing.Function.Name.ToUpperInvariant();
        if (Lacking(named, typing.Needs, expression) is { } lacked)
            return lacked;
        if (expression is FunctionCall withClauses)
        {
            foreach (var entry in CallClauses.All)
            {
                if (entry.Present(withClauses) && Lacking($"{entry.Written} in {named}", entry.Needs, expression) is { } clauseLacked)
                    return clauseLacked;
            }
        }

        // Read as the call without it, a clause would make the claim one about another call: json_query(x WITH ARRAY WRAPPER)
        // is an array, not x (decision 0113).
        if (expression is FunctionCall clauses && (CallClauses.Of(clauses) & ~typing.Reads) is var unread and not Clause.None)
            return NotModelled(expression, $"{CallClauses.Written(unread)} in a call of {typing.Function.Name.ToUpperInvariant()} is not modelled.");

        int? count = expression switch
        {
            FunctionCall call => call.Parameters.Count,
            LeftFunctionCall left => left.Parameters.Count,
            RightFunctionCall right => right.Parameters.Count,
            PartitionFunctionCall partition => partition.Parameters.Count,
            _ => null,
        };
        if (typing.Arity is var (least, most) && count is { } n && (n < least || n > most))
        {
            return typing.OtherForms switch
            {
                OtherForms.FormNotModelled => NotModelled(expression, "this form of the function is not modelled."),
                OtherForms.AggregateNotModelled => AggregateNotModelled((FunctionCall)expression),
                OtherForms.WindowNotModelled => WindowNotModelled((FunctionCall)expression),
                _ => Value.Unknown(Unsupported(IrUnknownReason.UnsupportedExpression, $"The expression {Text(expression)} is not modelled yet.", At(expression))),
            };
        }

        return type(this, expression, scope);
    }

    /// <summary>
    /// Unknown, when the database's level is known and below the least level <paramref name="needs"/> names: the construct is an
    /// error there, so a type for it would describe a statement the database never runs. Null at any other level, and where the
    /// level isn't known, since below its level the construct is an error, never another value (decision 0231): a rowset function's
    /// name that the project's own function may answer to isn't read as the built-in's there (<see cref="OwnRowsetFunctions"/>).
    /// </summary>
    /// <param name="what">The construct, as SQL writes it.</param>
    /// <param name="needs">Its least level; null for every level.</param>
    /// <param name="at">Where it is written.</param>
    private Value? Lacking(string what, LevelNeeded? needs, TSqlFragment at) =>
        LackingReason(what, needs) is { } reason ? Value.Unknown(Unsupported(IrUnknownReason.UnsupportedSource, reason, At(at))) : null;

    /// <summary>A rowset function's rows, unknown as <see cref="Lacking"/> says; null where its level has it or isn't known.</summary>
    /// <param name="function">The function, whose row gives its level.</param>
    /// <param name="at">The call.</param>
    /// <param name="instead">What the call's own form is named and needs in place of the row's, as <c>OPENJSON ... WITH</c> does.</param>
    private LocalRelationValues? LackingRows(BuiltInFunction function, TSqlFragment at, (string What, LevelNeeded Needs)? instead = null) =>
        LackingReason(instead?.What ?? function.Name.ToUpperInvariant(), instead?.Needs ?? TypingByFunction[function].Needs) is { } reason
            ? LocalRelationValues.Unknown(Unsupported(IrUnknownReason.UnsupportedSource, reason, At(at)))
            : null;

    private string? LackingReason(string what, LevelNeeded? needs) =>
        needs is { } n && model.CompatibilityLevel is { } level && level < n.Level ? n.Reason(what, LevelSource(), level) : null;

    /// <summary>
    /// A number a function gives only within a range the engine fixes: its least and greatest values are those, in place of its
    /// type's own, from the engine (<see cref="IrFactSourceKind.Engine"/>, named by the function). The function table applies it,
    /// beside the rule it states: ASCII's byte, 0 to 255, whatever the character or collation, since it reads the string as
    /// varchar (observed: Ascii_is_a_byte_from_0_to_255_whatever_the_character_or_collation); the 0 or 1 of ISDATE and ISJSON
    /// (Isdate_and_isjson_give_0_or_1_and_isjson_null_for_null), ISNUMERIC (Isnumeric_is_an_int_of_0_or_1_never_null_even_for_null)
    /// and JSON_PATH_EXISTS (Json_path_exists_is_an_int_of_0_or_1_and_null_only_for_a_null_document), and JSON_CONTAINS
    /// (Json_contains_is_0_or_1_null_where_its_path_finds_nothing_and_0_for_a_null_search_value); XACT_STATE's -1 to 1
    /// (Xact_state_is_a_smallint_of_minus_1_0_or_1_and_never_null_in_any_state); REGEXP_INSTR's and REGEXP_COUNT's from 0;
    /// STRING_SPLIT's ordinal, a bigint from 1; and the fuzzy-matching functions' ranges
    /// (The_fuzzy_matching_functions_stay_within_their_ranges_over_strings_at_their_edges): EDIT_DISTANCE from 0 (and at most one more
    /// than a literal maximum from 0, <see cref="EditDistanceMost"/>), the similarities
    /// 0 to 100, and JARO_WINKLER_DISTANCE, a float, 0 to 1, whose inclusive bounds hold however the float is rounded on its way; and CUME_DIST's
    /// and PERCENT_RANK's, floats too, 0 to 1 (Cume_dist_and_percent_rank_are_floats_from_0_to_1_and_never_null).
    /// </summary>
    private static Value Within(Value value, long least, long greatest, string function)
    {
        if (value.Shape is not ScalarShape scalar)
            return value;
        var from = new IrFactSource(IrFactSourceKind.Engine, function);
        var facets = (scalar.Type.Facets ?? new IrFacets()) with
        {
            Min = new IrBound(least.ToString(CultureInfo.InvariantCulture), true, from),
            Max = new IrBound(greatest.ToString(CultureInfo.InvariantCulture), true, from),
        };
        return value with { Shape = scalar with { Type = scalar.Type with { Facets = facets } } };
    }
}
