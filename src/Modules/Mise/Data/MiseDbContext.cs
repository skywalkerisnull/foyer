using Microsoft.EntityFrameworkCore;

namespace Mise.Server.Data;

public sealed class MiseDbContext(DbContextOptions<MiseDbContext> options) : PartDbContext(options)
{
    /// <summary>The number of the call this is for, when it came from a phone: written with the first thing that's saved, so both are there or neither (DoneOnce).</summary>
    internal SentChangeEntity? Once { get; set; }

    public override async Task<int> SaveChangesAsync(bool acceptAllChangesOnSuccess, CancellationToken cancellationToken = default)
    {
        if (Once is { } once && ChangeTracker.HasChanges() && Entry(once).State == EntityState.Detached) SentChanges.Add(once);
        var saved = await base.SaveChangesAsync(acceptAllChangesOnSuccess, cancellationToken);
        if (Once is { } written && Entry(written).State == EntityState.Unchanged) Once = null;
        return saved;
    }

    public DbSet<RecipeEntity> Recipes => Set<RecipeEntity>();
    public DbSet<MealEntryEntity> MealEntries => Set<MealEntryEntity>();
    public DbSet<CookOnceEntity> CookOnce => Set<CookOnceEntity>();
    public DbSet<MealVoteEntity> MealVotes => Set<MealVoteEntity>();
    public DbSet<ShoppingCheckEntity> ShoppingChecks => Set<ShoppingCheckEntity>();
    public DbSet<ShoppedWeekEntity> ShoppedWeeks => Set<ShoppedWeekEntity>();
    public DbSet<ProductNotSameEntity> ProductsNotSame => Set<ProductNotSameEntity>();
    public DbSet<ShopProductEntity> ShopProducts => Set<ShopProductEntity>();
    public DbSet<ProductSearchEntity> ProductSearches => Set<ProductSearchEntity>();
    public DbSet<ColesSendEntity> ColesSends => Set<ColesSendEntity>();
    public DbSet<ShoppingGotEntity> ShoppingGot => Set<ShoppingGotEntity>();
    public DbSet<ShoppingHomeEntity> ShoppingHome => Set<ShoppingHomeEntity>();
    public DbSet<ShoppingBeganEntity> ShoppingBegan => Set<ShoppingBeganEntity>();
    public DbSet<ShoppingStartEntity> ShoppingStarts => Set<ShoppingStartEntity>();
    public DbSet<ShoppingSendEntity> ShoppingSends => Set<ShoppingSendEntity>();
    public DbSet<ShoppingSendShareEntity> ShoppingSendShares => Set<ShoppingSendShareEntity>();
    public DbSet<FreezerBatchEntity> FreezerBatches => Set<FreezerBatchEntity>();
    public DbSet<TakeawayPlaceEntity> TakeawayPlaces => Set<TakeawayPlaceEntity>();
    public DbSet<SavedMealEntity> SavedMeals => Set<SavedMealEntity>();
    public DbSet<SavedMealDishEntity> SavedMealDishes => Set<SavedMealDishEntity>();
    public DbSet<PantryItemEntity> PantryItems => Set<PantryItemEntity>();
    public DbSet<ProductLinkEntity> ProductLinks => Set<ProductLinkEntity>();
    public DbSet<RoastProfileEntity> RoastProfiles => Set<RoastProfileEntity>();
    public DbSet<PersonEntity> People => Set<PersonEntity>();
    public DbSet<AbsenceEntity> Absences => Set<AbsenceEntity>();
    public DbSet<MealEntryEaterEntity> MealEntryEaters => Set<MealEntryEaterEntity>();
    public DbSet<CookSessionEntity> CookSessions => Set<CookSessionEntity>();
    public DbSet<CookSessionCookEntity> CookSessionCooks => Set<CookSessionCookEntity>();
    public DbSet<CookSessionStepEntity> CookSessionSteps => Set<CookSessionStepEntity>();
    public DbSet<CookSessionTickEntity> CookSessionTicks => Set<CookSessionTickEntity>();
    public DbSet<CookSessionTimerEntity> CookSessionTimers => Set<CookSessionTimerEntity>();
    public DbSet<CookHelpMessageEntity> CookHelpMessages => Set<CookHelpMessageEntity>();
    public DbSet<RecipeNoteEntity> RecipeNotes => Set<RecipeNoteEntity>();
    public DbSet<RecipeChangesEntity> RecipeChanges => Set<RecipeChangesEntity>();
    public DbSet<RecipePhotoEntity> RecipePhotos => Set<RecipePhotoEntity>();
    public DbSet<CookHelpPhotoEntity> CookHelpPhotos => Set<CookHelpPhotoEntity>();
    public DbSet<CookHelpDraftEntity> CookHelpDrafts => Set<CookHelpDraftEntity>();
    public DbSet<CookHelpUseEntity> CookHelpUses => Set<CookHelpUseEntity>();
    public DbSet<KitchenTimerEntity> KitchenTimers => Set<KitchenTimerEntity>();
    public DbSet<SentChangeEntity> SentChanges => Set<SentChangeEntity>();
    public DbSet<MealEntryCookEntity> MealEntryCooks => Set<MealEntryCookEntity>();
    public DbSet<ReminderTrialEntity> ReminderTrials => Set<ReminderTrialEntity>();
    public DbSet<PlanNewsEntity> PlanNews => Set<PlanNewsEntity>();
    public DbSet<MealEntryPartEntity> MealEntryParts => Set<MealEntryPartEntity>();
    public DbSet<PizzaEntity> Pizzas => Set<PizzaEntity>();
    public DbSet<PizzaToppingEntity> PizzaToppings => Set<PizzaToppingEntity>();
    public DbSet<PizzaMadeEntity> PizzaMade => Set<PizzaMadeEntity>();
    public DbSet<MealLineEntity> MealLines => Set<MealLineEntity>();
    public DbSet<SavedMealPartEntity> SavedMealParts => Set<SavedMealPartEntity>();
    public DbSet<WeekChangeEntity> WeekChanges => Set<WeekChangeEntity>();
    public DbSet<WeekChangeMealEntity> WeekChangeMeals => Set<WeekChangeMealEntity>();

    /// <summary>PostgreSQL's array_to_string, so tag search can run in the database.</summary>
    public static string ArrayToString(string[] array, string separator) => throw new NotSupportedException("Database-only function.");

    /// <summary>The filter that hides what was left with a home they've moved out of.</summary>
    public const string Here = "here";

    protected override void OnPartModelCreating(ModelBuilder model)
    {
        model.HasDbFunction(typeof(MiseDbContext).GetMethod(nameof(ArrayToString))!).HasName("array_to_string").IsBuiltIn();

        model.Entity<RecipeEntity>(e =>
        {
            e.ToTable("recipes");
            e.HasKey(r => r.Id);
            e.Property(r => r.Id).HasColumnName("id");
            e.Property(r => r.Title).HasColumnName("title").HasMaxLength(200).IsRequired();
            e.Property(r => r.Description).HasColumnName("description").HasMaxLength(4000).IsRequired();
            e.Property(r => r.Servings).HasColumnName("servings");
            e.Property(r => r.PrepMinutes).HasColumnName("prep_minutes");
            e.Property(r => r.CookMinutes).HasColumnName("cook_minutes");
            e.Property(r => r.SourceUrl).HasColumnName("source_url").HasMaxLength(2000).IsRequired();
            e.PrimitiveCollection(r => r.Tags).HasColumnName("tags").HasColumnType("text[]").IsRequired();
            e.Property(r => r.RoastProfileId).HasColumnName("roast_profile_id");
            e.Property(r => r.Batchable).HasColumnName("batchable").HasDefaultValue(false);
            e.Property(r => r.Course).HasColumnName("course").HasDefaultValue((short)0);
            e.Property(r => r.SidesOffer).HasColumnName("sides_offer").HasDefaultValue((short)0);
            e.Property(r => r.MakesQuantity).HasColumnName("makes_quantity").HasPrecision(9, 2).HasDefaultValue(0m);
            e.Property(r => r.MakesUnit).HasColumnName("makes_unit").HasMaxLength(100).IsRequired().HasDefaultValue("");
            e.Property(r => r.Amounts).HasColumnName("amounts").HasDefaultValue((short)0);
            e.Property(r => r.Equipment).HasColumnName("equipment").HasDefaultValue((short)0);
            e.Property(r => r.EquipmentFound).HasColumnName("equipment_found");
            e.Property(r => r.Bases).HasColumnName("bases").HasDefaultValue(0);
            e.Property(r => r.BaseMm).HasColumnName("base_mm").HasDefaultValue(0);
            // Deleting a roasting profile just removes the recipe's timer.
            e.HasOne<RoastProfileEntity>().WithMany().HasForeignKey(r => r.RoastProfileId).OnDelete(DeleteBehavior.SetNull);
            e.Property(r => r.CreatedAt).HasColumnName("created_at");
            e.Property(r => r.UpdatedAt).HasColumnName("updated_at");
            e.HasIndex(r => r.UpdatedAt);
            e.ToTable(t =>
            {
                t.HasCheckConstraint("ck_recipes_servings_positive", "servings >= 1");
                t.HasCheckConstraint("ck_recipes_course", "course BETWEEN 0 AND 5");
                t.HasCheckConstraint("ck_recipes_equipment", "equipment BETWEEN 0 AND 100 AND equipment_found BETWEEN 0 AND 100");
                t.HasCheckConstraint("ck_recipes_amounts", "amounts BETWEEN 0 AND 2");
                t.HasCheckConstraint("ck_recipes_sides_offer", "sides_offer BETWEEN 0 AND 2");
                t.HasCheckConstraint("ck_recipes_bases", "(bases = 0 AND base_mm = 0) OR (bases BETWEEN 1 AND 50 AND base_mm BETWEEN 100 AND 600)");
            });

            e.HasMany(r => r.Ingredients).WithOne().HasForeignKey(i => i.RecipeId).OnDelete(DeleteBehavior.Cascade);
            e.HasMany(r => r.Steps).WithOne().HasForeignKey(s => s.RecipeId).OnDelete(DeleteBehavior.Cascade);
        });

        model.Entity<RecipeIngredientEntity>(e =>
        {
            e.ToTable("recipe_ingredients");
            e.HasKey(i => new { i.RecipeId, i.Position });
            e.Property(i => i.RecipeId).HasColumnName("recipe_id");
            e.Property(i => i.Position).HasColumnName("position");
            e.Property(i => i.Quantity).HasColumnName("quantity").HasPrecision(12, 4);
            e.Property(i => i.Unit).HasColumnName("unit").HasMaxLength(32).IsRequired();
            e.Property(i => i.Name).HasColumnName("name").HasMaxLength(200).IsRequired();
            e.Property(i => i.Note).HasColumnName("note").HasMaxLength(500).IsRequired();
            e.Property(i => i.OriginalText).HasColumnName("original_text").HasMaxLength(500).IsRequired();
            e.Property(i => i.PickGroup).HasColumnName("pick_group").HasMaxLength(50).IsRequired().HasDefaultValue("");
            e.Property(i => i.PickedByDefault).HasColumnName("picked_by_default").HasDefaultValue(false);
            e.Property(i => i.PickOne).HasColumnName("pick_one").HasDefaultValue(false);
            e.Property(i => i.SecondQuantity).HasColumnName("second_quantity").HasPrecision(12, 4);
            e.Property(i => i.SecondUnit).HasColumnName("second_unit").HasMaxLength(32).IsRequired().HasDefaultValue("");
            e.ToTable(t => t.HasCheckConstraint("ck_recipe_ingredients_second",
                "(second_quantity IS NULL AND second_unit = '') OR (second_quantity > 0 AND second_unit <> '' AND quantity IS NOT NULL)"));
        });

        model.Entity<RecipeStepEntity>(e =>
        {
            e.ToTable("recipe_steps");
            e.HasKey(s => new { s.RecipeId, s.Position });
            e.Property(s => s.RecipeId).HasColumnName("recipe_id");
            e.Property(s => s.Position).HasColumnName("position");
            e.Property(s => s.Text).HasColumnName("text").HasMaxLength(4000).IsRequired();
            e.Property(s => s.TimingKind).HasColumnName("timing_kind").HasDefaultValue((short)1);
            e.Property(s => s.TimingMinutes).HasColumnName("timing_minutes").HasDefaultValue(0);
            e.Property(s => s.MinutesPerKg).HasColumnName("minutes_per_kg").HasPrecision(6, 2).HasDefaultValue(0m);
            e.Property(s => s.PlusMinutes).HasColumnName("plus_minutes").HasDefaultValue(0);
            e.Property(s => s.RoastStage).HasColumnName("roast_stage").HasDefaultValue((short)0);
            e.ToTable(t => t.HasCheckConstraint("ck_recipe_steps_timing",
                "timing_kind BETWEEN 1 AND 5"
                + " AND (timing_kind <> 2 OR timing_minutes BETWEEN 1 AND 1440)"
                + " AND (timing_kind <> 3 OR (minutes_per_kg > 0 AND minutes_per_kg <= 600 AND plus_minutes BETWEEN 0 AND 1440))"
                + " AND (timing_kind <> 4 OR roast_stage BETWEEN 1 AND 3)"
                + " AND (timing_kind <> 5 OR (wait_shortest >= 60 AND wait_shortest <= wait_minutes AND wait_minutes <= wait_longest AND wait_longest <= 40320 AND wait_place BETWEEN 0 AND 3))"));
            e.Property(s => s.WaitMinutes).HasColumnName("wait_minutes").HasDefaultValue(0);
            e.Property(s => s.WaitShortest).HasColumnName("wait_shortest").HasDefaultValue(0);
            e.Property(s => s.WaitLongest).HasColumnName("wait_longest").HasDefaultValue(0);
            e.Property(s => s.WaitPlace).HasColumnName("wait_place").HasDefaultValue((short)0);
            e.Property(s => s.PartName).HasColumnName("part_name").HasMaxLength(60).IsRequired().HasDefaultValue("");
            e.Property(s => s.Appliance).HasColumnName("appliance").HasDefaultValue((short)0);
            e.Property(s => s.Celsius).HasColumnName("celsius").HasDefaultValue(0);
            e.ToTable(t => t.HasCheckConstraint("ck_recipe_steps_heat",
                "appliance BETWEEN 0 AND 2 AND (celsius = 0 OR (appliance > 0 AND celsius BETWEEN 30 AND 300))"));
        });

        model.Entity<RecipeNoteEntity>(e =>
        {
            e.ToTable("recipe_notes");
            e.HasKey(n => n.Id);
            e.Property(n => n.Id).HasColumnName("id").ValueGeneratedNever();
            e.Property(n => n.RecipeId).HasColumnName("recipe_id");
            e.Property(n => n.Text).HasColumnName("text").HasMaxLength(500).IsRequired();
            e.Property(n => n.PersonId).HasColumnName("person_id");
            e.Property(n => n.SessionId).HasColumnName("session_id");
            e.Property(n => n.CreatedAt).HasColumnName("created_at");
            e.Property(n => n.ChangesId).HasColumnName("changes_id");
            e.HasIndex(n => new { n.RecipeId, n.CreatedAt });
            e.HasOne<RecipeEntity>().WithMany().HasForeignKey(n => n.RecipeId).OnDelete(DeleteBehavior.Cascade);
            e.HasOne<PersonEntity>().WithMany().HasForeignKey(n => n.PersonId).OnDelete(DeleteBehavior.SetNull);
            e.HasOne<CookSessionEntity>().WithMany().HasForeignKey(n => n.SessionId).OnDelete(DeleteBehavior.SetNull);
            e.HasOne<RecipeChangesEntity>().WithMany().HasForeignKey(n => n.ChangesId).OnDelete(DeleteBehavior.SetNull);
        });

        model.Entity<RecipeChangesEntity>(e =>
        {
            e.ToTable("recipe_changes", t => t.HasCheckConstraint("ck_recipe_changes_state", "source IN (1, 2) AND state BETWEEN 1 AND 4"));
            e.HasKey(c => c.Id);
            e.Property(c => c.Id).HasColumnName("id").ValueGeneratedNever();
            e.Property(c => c.RecipeId).HasColumnName("recipe_id");
            e.Property(c => c.Source).HasColumnName("source");
            e.Property(c => c.State).HasColumnName("state");
            e.Property(c => c.SentTo).HasColumnName("sent_to").HasMaxLength(200).IsRequired();
            e.Property(c => c.CreatedAt).HasColumnName("created_at");
            e.Property(c => c.MadeAt).HasColumnName("made_at");
            e.Property(c => c.MadeBy).HasColumnName("made_by");
            e.HasIndex(c => new { c.RecipeId, c.State });
            e.HasOne<RecipeEntity>().WithMany().HasForeignKey(c => c.RecipeId).OnDelete(DeleteBehavior.Cascade);
            e.HasOne<PersonEntity>().WithMany().HasForeignKey(c => c.MadeBy).OnDelete(DeleteBehavior.SetNull);
            e.HasMany(c => c.Changes).WithOne().HasForeignKey(c => c.ChangesId).OnDelete(DeleteBehavior.Cascade);
        });

        model.Entity<RecipeChangeEntity>(e =>
        {
            e.ToTable("recipe_change_lines", t => t.HasCheckConstraint("ck_recipe_change_lines_kind", "kind BETWEEN 1 AND 3"));
            e.HasKey(c => new { c.ChangesId, c.Number });
            e.Property(c => c.ChangesId).HasColumnName("changes_id");
            e.Property(c => c.Number).HasColumnName("number");
            e.Property(c => c.Kind).HasColumnName("kind");
            e.Property(c => c.Line).HasColumnName("line");
            e.Property(c => c.PickGroup).HasColumnName("pick_group").IsRequired();
            e.Property(c => c.Before).HasColumnName("before_text").IsRequired();
            e.Property(c => c.After).HasColumnName("after_text").IsRequired();
            e.Property(c => c.BeforeMinutes).HasColumnName("before_minutes");
            e.Property(c => c.AfterMinutes).HasColumnName("after_minutes");
            e.Property(c => c.NoteId).HasColumnName("note_id");
            e.Property(c => c.FromNote).HasColumnName("from_note").HasMaxLength(500).IsRequired();
            e.Property(c => c.Made).HasColumnName("made");
        });

        model.Entity<RecipePhotoEntity>(e =>
        {
            e.ToTable("recipe_photos");
            e.HasKey(p => p.Id);
            e.Property(p => p.Id).HasColumnName("id").ValueGeneratedNever();
            e.Property(p => p.RecipeId).HasColumnName("recipe_id");
            e.Property(p => p.Position).HasColumnName("position");
            e.Property(p => p.StepPosition).HasColumnName("step_position");
            e.Property(p => p.Caption).HasColumnName("caption").HasMaxLength(200).IsRequired();
            e.Property(p => p.Width).HasColumnName("width");
            e.Property(p => p.Height).HasColumnName("height");
            e.Property(p => p.SmallWidth).HasColumnName("small_width");
            e.Property(p => p.SmallHeight).HasColumnName("small_height");
            e.Property(p => p.SizeBytes).HasColumnName("size_bytes");
            e.Property(p => p.AddedAt).HasColumnName("added_at");
            e.HasIndex(p => new { p.RecipeId, p.Position });
            e.HasOne<RecipeEntity>().WithMany(r => r.Photos).HasForeignKey(p => p.RecipeId).OnDelete(DeleteBehavior.Cascade);
        });

        model.HasFiles();

        model.Entity<MealEntryEntity>(e =>
        {
            e.ToTable("meal_entries");
            e.HasKey(m => m.Id);
            e.Property(m => m.Id).HasColumnName("id");
            e.Property(m => m.Date).HasColumnName("date");
            e.Property(m => m.Slot).HasColumnName("slot");
            e.Property(m => m.RecipeId).HasColumnName("recipe_id");
            e.Property(m => m.ServingsOverride).HasColumnName("servings_override");
            e.PrimitiveCollection(m => m.Picks).HasColumnName("picks").HasColumnType("text[]");
            e.Property(m => m.ServeTime).HasColumnName("serve_time").HasColumnType("time");
            e.Property(m => m.WeightGrams).HasColumnName("weight_grams");
            e.Property(m => m.Doneness).HasColumnName("doneness");
            e.Property(m => m.PizzaMm).HasColumnName("pizza_mm");
            e.Property(m => m.PizzasTonight).HasColumnName("pizzas_tonight");
            e.ToTable(t => t.HasCheckConstraint("ck_meal_entries_pizza",
                "(pizza_mm IS NULL AND pizzas_tonight IS NULL) OR (kind IN (1, 5) AND with_entry_id IS NULL AND NOT freezer_cook AND (pizza_mm BETWEEN 100 AND 600 OR pizza_mm = 0) AND (pizzas_tonight IS NULL OR pizzas_tonight BETWEEN 0 AND 40))"));
            e.Property(m => m.SavedMealId).HasColumnName("saved_meal_id");
            e.Property(m => m.MealName).HasColumnName("meal_name").HasMaxLength(80).IsRequired().HasDefaultValue("");
            e.Property(m => m.Each).HasColumnName("each").HasMaxLength(30).IsRequired().HasDefaultValue("");
            e.Property(m => m.ForChoice).HasColumnName("for_choice").HasDefaultValue(false);
            e.HasOne<SavedMealEntity>().WithMany().HasForeignKey(m => m.SavedMealId).OnDelete(DeleteBehavior.SetNull);
            e.HasMany(m => m.Lines).WithOne().HasForeignKey(l => l.EntryId).OnDelete(DeleteBehavior.Cascade);
            e.HasMany(m => m.Pizzas).WithOne().HasForeignKey(p => p.EntryId).OnDelete(DeleteBehavior.Cascade);
            e.ToTable(t => t.HasCheckConstraint("ck_meal_entries_roast",
                "(weight_grams IS NULL OR weight_grams BETWEEN 100 AND 15000) AND (doneness IS NULL OR doneness BETWEEN 0 AND 5)"));
            e.Property(m => m.PortionsTaken).HasColumnName("portions_taken").HasDefaultValue(0);
            e.Property(m => m.FreezerBatchId).HasColumnName("freezer_batch_id");
            e.Property(m => m.Title).HasColumnName("title").HasMaxLength(200).IsRequired().HasDefaultValue("");
            e.Property(m => m.ExtraToFreeze).HasColumnName("extra_to_freeze").HasDefaultValue(0);
            e.Property(m => m.Cooked).HasColumnName("cooked").HasDefaultValue(false);
            e.Property(m => m.FreezerCook).HasColumnName("freezer_cook").HasDefaultValue(false);
            e.Property(m => m.Status).HasColumnName("status");
            e.Property(m => m.Kind).HasColumnName("kind");
            e.Property(m => m.WithEntryId).HasColumnName("with_entry_id");
            e.Property(m => m.Course).HasColumnName("course").HasDefaultValue((short)0);
            e.Property(m => m.LeftoversOfEntryId).HasColumnName("leftovers_of_entry_id");
            e.Property(m => m.TakeawayPlaceId).HasColumnName("takeaway_place_id");
            e.Property(m => m.Note).HasColumnName("note").HasMaxLength(200).IsRequired().HasDefaultValue("");
            e.Property(m => m.ShoppingWeek).HasColumnName("shopping_week");
            e.Property(m => m.CookAheadOn).HasColumnName("cook_ahead_on");
            e.Property(m => m.CookAheadAt).HasColumnName("cook_ahead_at");
            e.Ignore(m => m.CookedOn);
            e.HasIndex(m => m.CookAheadOn).HasFilter("cook_ahead_on IS NOT NULL");
            e.Property(m => m.MovedFrom).HasColumnName("moved_from");
            e.Property(m => m.Reason).HasColumnName("reason").HasMaxLength(200).IsRequired().HasDefaultValue("");
            e.Property(m => m.CreatedBy).HasColumnName("created_by").HasMaxLength(200).IsRequired();
            e.Property(m => m.CreatedByPersonId).HasColumnName("created_by_person_id");
            e.HasOne<PersonRow>().WithMany().HasForeignKey(m => m.CreatedByPersonId).OnDelete(DeleteBehavior.SetNull);
            e.Property(m => m.CreatedAt).HasColumnName("created_at");
            e.Property(m => m.PlacedAt).HasColumnName("placed_at");
            e.HasIndex(m => new { m.Date, m.Slot });
            e.HasIndex(m => m.ShoppingWeek);
            e.ToTable(t =>
            {
                t.HasCheckConstraint("ck_meal_entries_servings_override", "servings_override BETWEEN 1 AND 100");
                t.HasCheckConstraint("ck_meal_entries_portions_taken", "portions_taken BETWEEN 0 AND 100");
                t.HasCheckConstraint("ck_meal_entries_slot", "slot BETWEEN 1 AND 5");
                t.HasCheckConstraint("ck_meal_entries_status", "status BETWEEN 1 AND 3");
                t.HasCheckConstraint("ck_meal_entries_extra_to_freeze", "extra_to_freeze BETWEEN 0 AND 100");
                t.HasCheckConstraint("ck_meal_entries_kind", "kind BETWEEN 1 AND 5");
                t.HasCheckConstraint("ck_meal_entries_cook_ahead", "(cook_ahead_on IS NULL) = (cook_ahead_at IS NULL) AND (cook_ahead_on IS NULL OR cook_ahead_on < date)");
                t.HasCheckConstraint("ck_meal_entries_course", "course BETWEEN 0 AND 5");
                t.HasCheckConstraint("ck_meal_entries_with", "with_entry_id IS NULL OR with_entry_id <> id");
                // Only the link matching the kind may be set. It may also be null: a deleted recipe,
                // batch or place leaves the meal on the plan by its title snapshot.
                t.HasCheckConstraint("ck_meal_entries_kind_link",
                    "(kind = 1 AND freezer_batch_id IS NULL AND leftovers_of_entry_id IS NULL AND takeaway_place_id IS NULL)"
                    + " OR (kind = 2 AND recipe_id IS NULL AND leftovers_of_entry_id IS NULL AND takeaway_place_id IS NULL)"
                    + " OR (kind = 3 AND recipe_id IS NULL AND freezer_batch_id IS NULL AND takeaway_place_id IS NULL)"
                    + " OR (kind = 4 AND recipe_id IS NULL AND freezer_batch_id IS NULL AND leftovers_of_entry_id IS NULL)"
                    + " OR (kind = 5 AND recipe_id IS NULL AND freezer_batch_id IS NULL AND leftovers_of_entry_id IS NULL AND takeaway_place_id IS NULL)");
                t.HasCheckConstraint("ck_meal_entries_extra_kind", "kind = 1 OR extra_to_freeze = 0");
            });
            // Deleting a recipe takes it off the plan.
            e.HasOne(m => m.Recipe).WithMany().HasForeignKey(m => m.RecipeId).OnDelete(DeleteBehavior.Cascade);
            e.HasMany(m => m.Votes).WithOne().HasForeignKey(v => v.EntryId).OnDelete(DeleteBehavior.Cascade);
            e.HasMany(m => m.Eaters).WithOne().HasForeignKey(x => x.EntryId).OnDelete(DeleteBehavior.Cascade);
            e.HasMany(m => m.Cooks).WithOne().HasForeignKey(x => x.EntryId).OnDelete(DeleteBehavior.Cascade);
            // Removing a freezer batch leaves meals already planned from it on the plan, by title.
            e.HasOne(m => m.FreezerBatch).WithMany().HasForeignKey(m => m.FreezerBatchId).OnDelete(DeleteBehavior.SetNull);
            e.HasOne(m => m.LeftoversOf).WithMany().HasForeignKey(m => m.LeftoversOfEntryId).OnDelete(DeleteBehavior.SetNull);
            // Deleting the main dish's recipe leaves the rest of the meal on the plan (removing the meal takes them too).
            e.HasOne(m => m.With).WithMany().HasForeignKey(m => m.WithEntryId).OnDelete(DeleteBehavior.SetNull);
            // Removing a takeaway place leaves its nights on the plan, by name.
            e.HasOne(m => m.TakeawayPlace).WithMany().HasForeignKey(m => m.TakeawayPlaceId).OnDelete(DeleteBehavior.SetNull);
        });

        model.Entity<TakeawayPlaceEntity>(e =>
        {
            e.ToTable("takeaway_places");
            e.Property(p => p.LeftWith).HasColumnName("left_with");
            e.HasQueryFilter(Here, p => p.LeftWith == null);
            e.HasKey(p => p.Id);
            e.Property(p => p.Id).HasColumnName("id");
            e.Property(p => p.Name).HasColumnName("name").HasMaxLength(80);
            e.Property(p => p.NameKey).HasColumnName("name_key").HasMaxLength(80);
            e.Property(p => p.MenuUrl).HasColumnName("menu_url").HasMaxLength(500).IsRequired();
            e.Property(p => p.Note).HasColumnName("note").HasMaxLength(200).IsRequired();
            e.Property(p => p.CreatedAt).HasColumnName("created_at");
            e.Property(p => p.UpdatedAt).HasColumnName("updated_at");
            e.HasIndex(p => p.NameKey).IsUnique().HasFilter("left_with IS NULL");
        });

        model.HasMoving();
        model.HasTakenBack();

        model.Entity<SavedMealEntity>(e =>
        {
            e.ToTable("saved_meals");
            e.HasKey(m => m.Id);
            e.Property(m => m.Id).HasColumnName("id").ValueGeneratedNever();
            e.Property(m => m.Name).HasColumnName("name").HasMaxLength(80);
            e.Property(m => m.NameKey).HasColumnName("name_key").HasMaxLength(80);
            e.Property(m => m.CreatedAt).HasColumnName("created_at");
            e.Property(m => m.UpdatedAt).HasColumnName("updated_at");
            e.HasIndex(m => m.NameKey).IsUnique();
            e.HasMany(m => m.Dishes).WithOne().HasForeignKey(d => d.SavedMealId).OnDelete(DeleteBehavior.Cascade);
            e.PrimitiveCollection(m => m.OtherNames).HasColumnName("other_names").HasColumnType("text[]").HasDefaultValueSql("'{}'");
            e.Property(m => m.Several).HasColumnName("several").HasDefaultValue(false);
            e.Property(m => m.SeveralCount).HasColumnName("several_count").HasDefaultValue(0);
            e.Property(m => m.Sized).HasColumnName("sized").HasDefaultValue(false);
            e.Property(m => m.SizeMm).HasColumnName("size_mm").HasDefaultValue(0);
            e.Property(m => m.WrittenMm).HasColumnName("written_mm").HasDefaultValue(0);
            e.Property(m => m.Each).HasColumnName("each").HasMaxLength(30).IsRequired().HasDefaultValue("");
            e.HasMany(m => m.Parts).WithOne().HasForeignKey(p => p.SavedMealId).OnDelete(DeleteBehavior.Cascade);
        });

        model.Entity<SavedMealPartEntity>(e =>
        {
            e.ToTable("saved_meal_parts", t => t.HasCheckConstraint("ck_saved_meal_parts", "kind BETWEEN 1 AND 12 AND at_least BETWEEN 0 AND 30 AND at_most BETWEEN 0 AND 30"));
            e.HasKey(p => p.Id);
            e.Property(p => p.Id).HasColumnName("id").ValueGeneratedNever();
            e.Property(p => p.SavedMealId).HasColumnName("saved_meal_id");
            e.Property(p => p.Position).HasColumnName("position");
            e.Property(p => p.Kind).HasColumnName("kind");
            e.Property(p => p.Word).HasColumnName("word").HasMaxLength(40).IsRequired();
            e.Property(p => p.PickMany).HasColumnName("pick_many");
            e.Property(p => p.AtLeast).HasColumnName("at_least");
            e.Property(p => p.AtMost).HasColumnName("at_most");
            e.Property(p => p.Required).HasColumnName("required");
            e.Property(p => p.AtTable).HasColumnName("at_table");
            e.Property(p => p.Shared).HasColumnName("shared");
            e.HasMany(p => p.Choices).WithOne().HasForeignKey(c => c.PartId).OnDelete(DeleteBehavior.Cascade);
        });

        model.Entity<SavedMealChoiceEntity>(e =>
        {
            e.ToTable("saved_meal_choices");
            e.HasKey(c => new { c.PartId, c.Position });
            e.Property(c => c.PartId).HasColumnName("part_id");
            e.Property(c => c.Usual).HasColumnName("usual");
            e.Property(c => c.CanBuy).HasColumnName("can_buy");
            LineColumns(e);
        });

        model.Entity<MealLineEntity>(e =>
        {
            e.ToTable("meal_lines", t => t.HasCheckConstraint("ck_meal_lines", "(entry_id IS NULL) <> (session_id IS NULL)"));
            e.HasKey(l => l.Id);
            e.Property(l => l.Id).HasColumnName("id").ValueGeneratedNever();
            e.Property(l => l.EntryId).HasColumnName("entry_id");
            e.Property(l => l.SessionId).HasColumnName("session_id");
            e.HasIndex(l => l.EntryId);
            e.HasIndex(l => l.SessionId);
            e.Property(l => l.FreezerBatchId).HasColumnName("freezer_batch_id");
            e.HasOne<FreezerBatchEntity>().WithMany().HasForeignKey(l => l.FreezerBatchId).OnDelete(DeleteBehavior.Cascade);
            LineColumns(e);
        });

        model.Entity<PizzaEntity>(e =>
        {
            e.ToTable("pizzas", t => t.HasCheckConstraint("ck_pizzas",
                "NOT (entry_id IS NOT NULL AND session_id IS NOT NULL) AND count BETWEEN 1 AND 40 AND (written_mm = 0 OR written_mm BETWEEN 100 AND 600)"));
            e.HasKey(p => p.Id);
            e.Property(p => p.Id).HasColumnName("id");
            e.Property(p => p.EntryId).HasColumnName("entry_id");
            e.Property(p => p.SessionId).HasColumnName("session_id");
            e.Property(p => p.Position).HasColumnName("position");
            e.Property(p => p.Name).HasColumnName("name").HasMaxLength(80).IsRequired();
            e.Property(p => p.NameKey).HasColumnName("name_key").HasMaxLength(80).IsRequired();
            e.Property(p => p.Count).HasColumnName("count");
            e.Property(p => p.WrittenMm).HasColumnName("written_mm");
            e.Property(p => p.CreatedAt).HasColumnName("created_at");
            e.HasIndex(p => p.EntryId);
            e.HasIndex(p => p.SessionId);
            // Those kept to use again belong to nothing, and each has a name of its own.
            e.Property(p => p.SavedMealId).HasColumnName("saved_meal_id");
            e.HasOne<SavedMealEntity>().WithMany().HasForeignKey(p => p.SavedMealId).OnDelete(DeleteBehavior.Cascade);
            e.HasIndex(p => p.NameKey).IsUnique().HasFilter("entry_id IS NULL AND session_id IS NULL AND saved_meal_id IS NULL").HasDatabaseName("ux_pizzas_kept_name");
            e.HasIndex(p => new { p.SavedMealId, p.NameKey }).IsUnique().HasFilter("saved_meal_id IS NOT NULL").HasDatabaseName("ux_pizzas_kind_name");
            e.HasMany(p => p.Toppings).WithOne().HasForeignKey(t => t.PizzaId).OnDelete(DeleteBehavior.Cascade);
        });

        model.Entity<PizzaToppingEntity>(e =>
        {
            e.ToTable("pizza_toppings", t => t.HasCheckConstraint("ck_pizza_toppings_second",
                "(second_quantity IS NULL AND second_unit = '') OR (second_quantity > 0 AND second_unit <> '' AND quantity IS NOT NULL)"));
            e.HasKey(t => new { t.PizzaId, t.Position });
            e.Property(t => t.PizzaId).HasColumnName("pizza_id");
            LineColumns(e);
        });

        model.Entity<PizzaMadeEntity>(e =>
        {
            e.ToTable("pizza_made");
            e.HasKey(m => new { m.PizzaId, m.RecipeId });
            e.Property(m => m.PizzaId).HasColumnName("pizza_id");
            e.Property(m => m.RecipeId).HasColumnName("recipe_id");
            e.PrimitiveCollection(m => m.Picks).HasColumnName("picks").HasColumnType("text[]");
            e.PrimitiveCollection(m => m.PickGroups).HasColumnName("pick_groups").HasColumnType("text[]");
            e.Property(m => m.Doneness).HasColumnName("doneness");
            e.HasOne<PizzaEntity>().WithMany().HasForeignKey(m => m.PizzaId).OnDelete(DeleteBehavior.Cascade);
            e.HasOne<RecipeEntity>().WithMany().HasForeignKey(m => m.RecipeId).OnDelete(DeleteBehavior.Cascade);
        });

        model.Entity<SavedMealDishEntity>(e =>
        {
            e.ToTable("saved_meal_dishes", t => t.HasCheckConstraint("ck_saved_meal_dishes_course", "course BETWEEN 0 AND 5"));
            e.HasKey(d => d.Id);
            e.Property(d => d.Id).HasColumnName("id").ValueGeneratedNever();
            e.Property(d => d.SavedMealId).HasColumnName("saved_meal_id");
            e.Property(d => d.Position).HasColumnName("position");
            e.Property(d => d.RecipeId).HasColumnName("recipe_id");
            e.Property(d => d.Title).HasColumnName("title").HasMaxLength(200);
            e.Property(d => d.Course).HasColumnName("course");
            // A deleted recipe leaves the dish by its title.
            e.HasOne(d => d.Recipe).WithMany().HasForeignKey(d => d.RecipeId).OnDelete(DeleteBehavior.SetNull);
        });

        model.Entity<PlanNewsEntity>(e =>
        {
            e.ToTable("plan_news");
            e.HasKey(n => n.Id);
            e.Property(n => n.Id).HasColumnName("id").ValueGeneratedNever();
            e.Property(n => n.What).HasColumnName("what").HasConversion<short>();
            e.Property(n => n.EntryId).HasColumnName("entry_id");
            e.Property(n => n.ActorSubject).HasColumnName("actor_subject").HasMaxLength(200);
            e.Property(n => n.ActorName).HasColumnName("actor_name").HasMaxLength(200);
            e.Property(n => n.At).HasColumnName("at");
            e.HasOne<MealEntryEntity>().WithMany().HasForeignKey(n => n.EntryId).OnDelete(DeleteBehavior.Cascade);
        });

        model.Entity<MealVoteEntity>(e =>
        {
            e.ToTable("meal_votes");
            e.HasKey(v => new { v.EntryId, v.VoterSubject });
            e.Property(v => v.EntryId).HasColumnName("entry_id");
            e.Property(v => v.VoterSubject).HasColumnName("voter_subject").HasMaxLength(200);
            e.Property(v => v.VoterName).HasColumnName("voter_name").HasMaxLength(200).IsRequired();
            e.Property(v => v.PersonId).HasColumnName("person_id");
            e.Property(v => v.CreatedAt).HasColumnName("created_at");
            e.HasOne(v => v.Person).WithMany().HasForeignKey(v => v.PersonId).OnDelete(DeleteBehavior.SetNull);
        });

        model.Entity<FreezerBatchEntity>(e =>
        {
            e.ToTable("freezer_batches", t =>
            {
                t.HasCheckConstraint("ck_freezer_batches_portions", "portions BETWEEN 0 AND 100");
                t.HasCheckConstraint("ck_freezer_batches_portions_per_container", "portions_per_container BETWEEN 0 AND 100");
            });
            e.HasKey(b => b.Id);
            e.Property(b => b.Id).HasColumnName("id");
            e.Property(b => b.Name).HasColumnName("name").HasMaxLength(200);
            e.Property(b => b.RecipeId).HasColumnName("recipe_id");
            e.Property(b => b.Portions).HasColumnName("portions");
            e.Property(b => b.PortionsPerContainer).HasColumnName("portions_per_container");
            e.Property(b => b.Part).HasColumnName("part").HasMaxLength(100).IsRequired();
            e.Property(b => b.FinishRecipeId).HasColumnName("finish_recipe_id");
            e.Property(b => b.FrozenOn).HasColumnName("frozen_on");
            e.Property(b => b.Note).HasColumnName("note").HasMaxLength(500).IsRequired();
            e.Property(b => b.CreatedAt).HasColumnName("created_at");
            e.Property(b => b.UpdatedAt).HasColumnName("updated_at");
            e.HasIndex(b => b.FrozenOn);
            // Deleting the recipe keeps the food in the freezer.
            e.HasOne<RecipeEntity>().WithMany().HasForeignKey(b => b.RecipeId).OnDelete(DeleteBehavior.SetNull);
            // Deleting the finishing recipe leaves the batch needing nothing more.
            e.HasOne(b => b.FinishRecipe).WithMany().HasForeignKey(b => b.FinishRecipeId).OnDelete(DeleteBehavior.SetNull);
        });

        model.Entity<RoastProfileEntity>(e =>
        {
            e.ToTable("roast_profiles", t =>
            {
                t.HasCheckConstraint("ck_roast_profiles_oven_c", "oven_c BETWEEN 50 AND 300");
                t.HasCheckConstraint("ck_roast_profiles_minutes", "bench_minutes BETWEEN 0 AND 120 AND initial_minutes BETWEEN 0 AND 240 AND rest_minutes BETWEEN 0 AND 240");
            });
            e.HasKey(p => p.Id);
            e.Property(p => p.Id).HasColumnName("id");
            e.Property(p => p.Name).HasColumnName("name").HasMaxLength(200);
            e.Property(p => p.OvenC).HasColumnName("oven_c");
            e.Property(p => p.BenchMinutes).HasColumnName("bench_minutes");
            e.Property(p => p.InitialMinutes).HasColumnName("initial_minutes");
            e.Property(p => p.InitialNote).HasColumnName("initial_note").HasMaxLength(200).IsRequired();
            e.Property(p => p.RestMinutes).HasColumnName("rest_minutes");
            e.Property(p => p.Notes).HasColumnName("notes").HasMaxLength(4000).IsRequired();
            e.Property(p => p.UpdatedAt).HasColumnName("updated_at");
            e.HasMany(p => p.Timings).WithOne().HasForeignKey(t => t.ProfileId).OnDelete(DeleteBehavior.Cascade);
        });

        model.Entity<RoastTimingEntity>(e =>
        {
            e.ToTable("roast_timings", t =>
            {
                t.HasCheckConstraint("ck_roast_timings_doneness", "doneness BETWEEN 1 AND 5");
                t.HasCheckConstraint("ck_roast_timings_values", "minutes_per_kg > 0 AND minutes_per_kg <= 600 AND target_core_c BETWEEN 30 AND 100");
            });
            e.HasKey(t => new { t.ProfileId, t.Doneness });
            e.Property(t => t.ProfileId).HasColumnName("profile_id");
            e.Property(t => t.Doneness).HasColumnName("doneness");
            e.Property(t => t.MinutesPerKg).HasColumnName("minutes_per_kg").HasPrecision(6, 2);
            e.Property(t => t.TargetCoreC).HasColumnName("target_core_c");
        });

        model.Entity<PantryItemEntity>(e =>
        {
            e.ToTable("pantry_items", t => t.HasCheckConstraint("ck_pantry_items_location", "location BETWEEN 1 AND 4"));
            e.HasKey(p => p.Id);
            e.Property(p => p.Id).HasColumnName("id");
            e.Property(p => p.Name).HasColumnName("name").HasMaxLength(200);
            e.Property(p => p.Key).HasColumnName("key").HasMaxLength(200);
            e.Property(p => p.Location).HasColumnName("location");
            e.Property(p => p.Note).HasColumnName("note").HasMaxLength(500).IsRequired();
            e.Property(p => p.InSeason).HasColumnName("in_season");
            e.Property(p => p.UpdatedAt).HasColumnName("updated_at");
            e.HasIndex(p => new { p.Key, p.Location }).IsUnique();
        });

        model.Entity<ProductLinkEntity>(e =>
        {
            e.ToTable("product_links", t => t.HasCheckConstraint("ck_product_links_store", "store BETWEEN 1 AND 5"));
            e.HasKey(p => p.Id);
            e.Property(p => p.Id).HasColumnName("id");
            e.Property(p => p.RecipeId).HasColumnName("recipe_id");
            e.Property(p => p.Ingredient).HasColumnName("ingredient").HasMaxLength(200);
            e.Property(p => p.IngredientKey).HasColumnName("ingredient_key").HasMaxLength(200);
            e.Property(p => p.Store).HasColumnName("store");
            e.Property(p => p.Url).HasColumnName("url").HasMaxLength(2000).IsRequired();
            e.Property(p => p.Stockcode).HasColumnName("stockcode").HasMaxLength(20).IsRequired();
            e.Property(p => p.Name).HasColumnName("name").HasMaxLength(200).IsRequired();
            e.Property(p => p.PackQuantity).HasColumnName("pack_quantity").HasPrecision(12, 3);
            e.Property(p => p.PackUnit).HasColumnName("pack_unit").HasMaxLength(8).IsRequired();
            e.Property(p => p.Usual).HasColumnName("usual");
            e.Property(p => p.UpdatedAt).HasColumnName("updated_at");
            e.HasOne(p => p.Recipe).WithMany().HasForeignKey(p => p.RecipeId).OnDelete(DeleteBehavior.Cascade);
            // One per store (other shops, 5, are told apart by address). The household's default has no recipe, so nulls count as equal.
            e.HasIndex(p => new { p.RecipeId, p.IngredientKey, p.Store }).IsUnique().AreNullsDistinct(false).HasFilter("store < 5");
        });

        model.Entity<ProductNotSameEntity>(e =>
        {
            e.ToTable("products_not_same");
            e.HasKey(n => new { n.Ingredient, n.Other });
            e.Property(n => n.Ingredient).HasColumnName("ingredient").HasMaxLength(200);
            e.Property(n => n.Other).HasColumnName("other").HasMaxLength(200);
        });

        model.Entity<ShoppingCheckEntity>(e =>
        {
            e.ToTable("shopping_checks");
            e.HasKey(c => new { c.WeekStart, c.ItemKey });
            e.Property(c => c.WeekStart).HasColumnName("week_start");
            e.Property(c => c.ItemKey).HasColumnName("item_key").HasMaxLength(200);
            e.Property(c => c.Checked).HasColumnName("checked").HasDefaultValue(true);
            e.Property(c => c.CheckedAt).HasColumnName("checked_at");
        });

        // Foyer's people, whose table is Foyer's: here so that what names one can point at them.
        model.Entity<PersonRow>(e =>
        {
            e.ToTable("people", "home", t => t.ExcludeFromMigrations());
            e.Property(p => p.Id).HasColumnName("id");
        });

        model.Entity<PersonEntity>(e =>
        {
            e.Property(p => p.HomePersonId).HasColumnName("person_id");
            e.HasOne<PersonRow>().WithMany().HasForeignKey(p => p.HomePersonId).OnDelete(DeleteBehavior.SetNull);
            e.HasIndex(p => p.HomePersonId).IsUnique();
            e.ToTable("people", t =>
            {
                t.HasCheckConstraint("ck_people_role", "role BETWEEN 1 AND 2");
                t.HasCheckConstraint("ck_people_portion", "portion IN (0.5, 0.75, 1, 1.5)");
                t.HasCheckConstraint("ck_people_avatar_colour", "avatar_colour BETWEEN 1 AND 5");
                t.HasCheckConstraint("ck_people_birth_year", "birth_year IS NULL OR birth_year BETWEEN 1900 AND 2200");
            });
            e.HasKey(p => p.Id);
            e.Property(p => p.Id).HasColumnName("id");
            e.Property(p => p.Name).HasColumnName("name").HasMaxLength(40);
            e.Property(p => p.NameKey).HasColumnName("name_key").HasMaxLength(40);
            e.Property(p => p.Role).HasColumnName("role");
            e.Property(p => p.Portion).HasColumnName("portion").HasColumnType("numeric(3,2)");
            e.PrimitiveCollection(p => p.Allergies).HasColumnName("allergies").HasColumnType("text[]").IsRequired();
            e.Property(p => p.AllergiesSaid).HasColumnName("allergies_said").HasDefaultValue(false);
            e.PrimitiveCollection(p => p.Dislikes).HasColumnName("dislikes").HasColumnType("text[]").IsRequired();
            e.Property(p => p.AvatarColour).HasColumnName("avatar_colour");
            e.Property(p => p.BirthYear).HasColumnName("birth_year");
            e.Property(p => p.Subject).HasColumnName("subject").HasMaxLength(200);
            e.Property(p => p.SubjectName).HasColumnName("subject_name").HasMaxLength(200).IsRequired();
            e.Property(p => p.ClaimableByName).HasColumnName("claimable_by_name");
            e.Property(p => p.CreatedAt).HasColumnName("created_at");
            e.Property(p => p.UpdatedAt).HasColumnName("updated_at");
            e.HasIndex(p => p.NameKey).IsUnique();
            e.HasIndex(p => p.Subject).IsUnique().HasFilter("subject IS NOT NULL");
        });

        model.Entity<AbsenceEntity>(e =>
        {
            e.ToTable("absences", t => t.HasCheckConstraint("ck_absences_slot", "slot BETWEEN 1 AND 5"));
            e.HasKey(a => new { a.PersonId, a.Date, a.Slot });
            e.Property(a => a.PersonId).HasColumnName("person_id");
            e.Property(a => a.Date).HasColumnName("date");
            e.Property(a => a.Slot).HasColumnName("slot");
            e.Property(a => a.Note).HasColumnName("note").HasMaxLength(80).IsRequired();
            e.Property(a => a.CreatedBy).HasColumnName("created_by").HasMaxLength(200).IsRequired();
            e.Property(a => a.CreatedByPersonId).HasColumnName("created_by_person_id");
            e.HasOne<PersonRow>().WithMany().HasForeignKey(a => a.CreatedByPersonId).OnDelete(DeleteBehavior.SetNull);
            e.Property(a => a.CreatedAt).HasColumnName("created_at");
            e.HasOne(a => a.Person).WithMany().HasForeignKey(a => a.PersonId).OnDelete(DeleteBehavior.Cascade);
            e.HasIndex(a => new { a.Date, a.Slot });
        });

        model.Entity<MealEntryEaterEntity>(e =>
        {
            e.ToTable("meal_entry_eaters");
            e.HasKey(x => new { x.EntryId, x.PersonId });
            e.Property(x => x.EntryId).HasColumnName("entry_id");
            e.Property(x => x.PersonId).HasColumnName("person_id");
            e.HasOne<PersonEntity>().WithMany().HasForeignKey(x => x.PersonId).OnDelete(DeleteBehavior.Cascade);
            e.HasIndex(x => x.PersonId);
        });

        model.Entity<ShoppedWeekEntity>(e =>
        {
            e.ToTable("shopped_weeks", t => t.HasCheckConstraint("ck_shopped_weeks_via", "via BETWEEN 1 AND 2"));
            e.HasKey(w => w.WeekStart);
            e.Property(w => w.WeekStart).HasColumnName("week_start");
            e.Property(w => w.Via).HasColumnName("via");
            e.Property(w => w.ShoppedBy).HasColumnName("shopped_by").HasMaxLength(200).IsRequired();
            e.Property(w => w.ShoppedByPersonId).HasColumnName("shopped_by_person_id");
            e.HasOne<PersonRow>().WithMany().HasForeignKey(w => w.ShoppedByPersonId).OnDelete(DeleteBehavior.SetNull);
            e.Property(w => w.ShoppedAt).HasColumnName("shopped_at");
        });

        model.Entity<ShopProductEntity>(e =>
        {
            e.ToTable("shop_products", t => t.HasCheckConstraint("ck_shop_products_store", "store BETWEEN 1 AND 5"));
            e.HasKey(p => new { p.Store, p.Stockcode });
            e.Property(p => p.Store).HasColumnName("store");
            e.Property(p => p.Stockcode).HasColumnName("stockcode").HasMaxLength(20);
            // Someone else's words: no lengths to trip over.
            e.Property(p => p.Brand).HasColumnName("brand").IsRequired();
            e.Property(p => p.Title).HasColumnName("title").IsRequired();
            e.Property(p => p.Grocery).HasColumnName("grocery").IsRequired();
            e.Property(p => p.Size).HasColumnName("size");
            e.Property(p => p.Unit).HasColumnName("unit").IsRequired();
            e.Property(p => p.PriceCents).HasColumnName("price_cents");
            e.Property(p => p.Barcode).HasColumnName("barcode").IsRequired();
            e.Property(p => p.SubstituteGroup).HasColumnName("substitute_group").IsRequired();
            e.Property(p => p.Alcohol).HasColumnName("alcohol");
            e.Property(p => p.UpdatedAt).HasColumnName("updated_at");
        });

        model.Entity<ProductSearchEntity>(e =>
        {
            e.ToTable("product_searches");
            e.HasKey(s => s.Words);
            e.Property(s => s.Words).HasColumnName("words").HasMaxLength(200);
            e.Property(s => s.SearchedAt).HasColumnName("searched_at");
            e.HasMany(s => s.Results).WithOne().HasForeignKey(r => r.Words).OnDelete(DeleteBehavior.Cascade);
        });

        model.Entity<ProductSearchResultEntity>(e =>
        {
            e.ToTable("product_search_results");
            e.HasKey(r => new { r.Words, r.Position });
            e.Property(r => r.Words).HasColumnName("words").HasMaxLength(200);
            e.Property(r => r.Position).HasColumnName("position");
            e.Property(r => r.Store).HasColumnName("store");
            e.Property(r => r.Stockcode).HasColumnName("stockcode").HasMaxLength(20);
            e.HasOne(r => r.Product).WithMany().HasForeignKey(r => new { r.Store, r.Stockcode }).OnDelete(DeleteBehavior.Cascade);
        });

        model.Entity<ShoppingBeganEntity>(e =>
        {
            e.ToTable("shopping_began");
            e.HasKey(b => b.Id);
            e.Property(b => b.Id).HasColumnName("id").ValueGeneratedNever();
            e.Property(b => b.At).HasColumnName("at").HasDefaultValueSql("now()");
        });

        model.Entity<ShoppingStartEntity>(e =>
        {
            e.ToTable("shopping_starts", t => t.HasCheckConstraint("ck_shopping_starts_kind", "kind BETWEEN 1 AND 4 AND (via IS NULL OR via BETWEEN 1 AND 2)"));
            e.HasKey(s => s.Number);
            e.Property(s => s.Number).HasColumnName("number").UseIdentityByDefaultColumn();
            e.Property(s => s.Kind).HasColumnName("kind");
            e.Property(s => s.WeekStart).HasColumnName("week_start");
            e.Property(s => s.Via).HasColumnName("via");
            e.Property(s => s.Count).HasColumnName("count");
            e.Property(s => s.At).HasColumnName("at");
            e.Property(s => s.By).HasColumnName("by").HasMaxLength(200).IsRequired();
            e.Property(s => s.ByPersonId).HasColumnName("by_person_id");
            e.HasOne<PersonRow>().WithMany().HasForeignKey(s => s.ByPersonId).OnDelete(DeleteBehavior.SetNull);
            e.Property(s => s.UndoneAt).HasColumnName("undone_at");
            e.Property(s => s.UndoneBy).HasColumnName("undone_by").HasMaxLength(200).IsRequired();
            e.Property(s => s.UndoneByPersonId).HasColumnName("undone_by_person_id");
            e.HasOne<PersonRow>().WithMany().HasForeignKey(s => s.UndoneByPersonId).OnDelete(DeleteBehavior.SetNull);
        });

        model.Entity<ShoppingGotEntity>(e =>
        {
            e.ToTable("shopping_got", t => t.HasCheckConstraint("ck_shopping_got_quantity", "quantity >= 0"));
            e.HasKey(g => g.Id);
            e.Property(g => g.Id).HasColumnName("id").UseIdentityByDefaultColumn();
            e.Property(g => g.Press).HasColumnName("press");
            e.Property(g => g.EntryId).HasColumnName("entry_id");
            e.Property(g => g.Ingredient).HasColumnName("ingredient").HasMaxLength(200).IsRequired();
            e.Property(g => g.Early).HasColumnName("early");
            e.Property(g => g.Unit).HasColumnName("unit").HasMaxLength(50).IsRequired();
            e.Property(g => g.Quantity).HasColumnName("quantity");
            e.Property(g => g.Needed).HasColumnName("needed");
            e.Property(g => g.At).HasColumnName("at");
            e.Property(g => g.By).HasColumnName("by").HasMaxLength(200).IsRequired();
            e.Property(g => g.ByPersonId).HasColumnName("by_person_id");
            e.HasOne<PersonRow>().WithMany().HasForeignKey(g => g.ByPersonId).OnDelete(DeleteBehavior.SetNull);
            e.Property(g => g.FromStart).HasColumnName("from_start");
            e.Property(g => g.ClearedBy).HasColumnName("cleared_by");
            e.HasOne(g => g.Entry).WithMany().HasForeignKey(g => g.EntryId).OnDelete(DeleteBehavior.Cascade);
            e.HasIndex(g => new { g.EntryId, g.Ingredient });
            e.HasIndex(g => g.Press);
        });

        model.Entity<ShoppingHomeEntity>(e =>
        {
            e.ToTable("shopping_home", t => t.HasCheckConstraint("ck_shopping_home_answer", "answer BETWEEN 0 AND 2 AND from_date <= until_date"));
            e.HasKey(h => h.Id);
            e.Property(h => h.Id).HasColumnName("id").UseIdentityByDefaultColumn();
            e.Property(h => h.Ingredient).HasColumnName("ingredient").HasMaxLength(200).IsRequired();
            e.Property(h => h.FromDate).HasColumnName("from_date");
            e.Property(h => h.UntilDate).HasColumnName("until_date");
            e.Property(h => h.Answer).HasColumnName("answer");
            e.Property(h => h.At).HasColumnName("at");
            e.Property(h => h.By).HasColumnName("by").HasMaxLength(200).IsRequired();
            e.Property(h => h.ByPersonId).HasColumnName("by_person_id");
            e.HasOne<PersonRow>().WithMany().HasForeignKey(h => h.ByPersonId).OnDelete(DeleteBehavior.SetNull);
            e.Property(h => h.FromStart).HasColumnName("from_start");
            e.Property(h => h.ClearedBy).HasColumnName("cleared_by");
            e.HasIndex(h => h.UntilDate);
        });

        model.Entity<ShoppingSendEntity>(e =>
        {
            e.ToTable("shopping_sends", t => t.HasCheckConstraint("ck_shopping_sends_quantity", "quantity > 0"));
            e.HasKey(s => s.Id);
            e.Property(s => s.Id).HasColumnName("id").UseIdentityByDefaultColumn();
            e.Property(s => s.Press).HasColumnName("press");
            e.Property(s => s.SentTo).HasColumnName("sent_to");
            e.Property(s => s.Again).HasColumnName("again");
            e.Property(s => s.Stockcode).HasColumnName("stockcode").HasMaxLength(20).IsRequired();
            e.Property(s => s.Name).HasColumnName("name").HasMaxLength(200).IsRequired();
            e.Property(s => s.Quantity).HasColumnName("quantity");
            e.Property(s => s.At).HasColumnName("at");
            e.Property(s => s.By).HasColumnName("by").HasMaxLength(200).IsRequired();
            e.Property(s => s.ByPersonId).HasColumnName("by_person_id");
            e.HasOne<PersonRow>().WithMany().HasForeignKey(s => s.ByPersonId).OnDelete(DeleteBehavior.SetNull);
            e.HasMany(s => s.Shares).WithOne().HasForeignKey(s => s.SendId).OnDelete(DeleteBehavior.Cascade);
            e.HasIndex(s => s.Press);
        });

        // No key to the meal: one sent for and then taken off the plan was still sent for.
        model.Entity<ShoppingSendShareEntity>(e =>
        {
            e.ToTable("shopping_send_shares");
            e.HasKey(s => new { s.SendId, s.EntryId, s.Ingredient, s.Early, s.Unit });
            e.Property(s => s.SendId).HasColumnName("send_id");
            e.Property(s => s.EntryId).HasColumnName("entry_id");
            e.Property(s => s.Ingredient).HasColumnName("ingredient").HasMaxLength(200);
            e.Property(s => s.Early).HasColumnName("early");
            e.Property(s => s.Unit).HasColumnName("unit").HasMaxLength(50);
            e.Property(s => s.Quantity).HasColumnName("quantity");
            e.HasIndex(s => s.EntryId);
        });

        model.Entity<ColesSendEntity>(e =>
        {
            e.ToTable("coles_sends", t => t.HasCheckConstraint("ck_coles_sends_quantity", "quantity > 0"));
            e.HasKey(s => new { s.WeekStart, s.Stockcode });
            e.Property(s => s.WeekStart).HasColumnName("week_start");
            e.Property(s => s.Stockcode).HasColumnName("stockcode").HasMaxLength(20);
            e.Property(s => s.Name).HasColumnName("name").HasMaxLength(200).IsRequired();
            e.Property(s => s.Quantity).HasColumnName("quantity");
            e.Property(s => s.SentBy).HasColumnName("sent_by").HasMaxLength(200).IsRequired();
            e.Property(s => s.SentByPersonId).HasColumnName("sent_by_person_id");
            e.HasOne<PersonRow>().WithMany().HasForeignKey(s => s.SentByPersonId).OnDelete(DeleteBehavior.SetNull);
            e.Property(s => s.SentAt).HasColumnName("sent_at");
        });

        model.Entity<CookSessionEntity>(e =>
        {
            e.ToTable("cook_sessions", t => t.HasCheckConstraint("ck_cook_sessions_inputs",
                "servings BETWEEN 1 AND 100 AND extra_to_freeze BETWEEN 0 AND 100 AND later_servings BETWEEN 0 AND 100 AND state IN (1, 2)"
                + " AND NOT (serve_time IS NOT NULL AND start_time IS NOT NULL)"));
            e.HasKey(s => s.Id);
            e.Property(s => s.Id).HasColumnName("id");
            e.PrimitiveCollection(s => s.Picks).HasColumnName("picks").HasColumnType("text[]");
            e.Property(s => s.RecipeId).HasColumnName("recipe_id");
            e.Property(s => s.MealEntryId).HasColumnName("meal_entry_id");
            e.Property(s => s.Servings).HasColumnName("servings");
            e.Property(s => s.ExtraToFreeze).HasColumnName("extra_to_freeze");
            e.Property(s => s.LaterServings).HasColumnName("later_servings").HasDefaultValue(0);
            e.Property(s => s.WeightGrams).HasColumnName("weight_grams");
            e.Property(s => s.Doneness).HasColumnName("doneness");
            e.Property(s => s.ServeTime).HasColumnName("serve_time");
            e.Property(s => s.StartTime).HasColumnName("start_time");
            e.Property(s => s.OvenHeats).HasColumnName("oven_heats");
            e.Property(s => s.AirFryerHeats).HasColumnName("air_fryer_heats");
            e.Property(s => s.PizzaMm).HasColumnName("pizza_mm");
            e.HasMany(s => s.Pizzas).WithOne().HasForeignKey(p => p.SessionId).OnDelete(DeleteBehavior.Cascade);
            e.Property(s => s.MealName).HasColumnName("meal_name").HasMaxLength(80).IsRequired().HasDefaultValue("");
            e.Property(s => s.Each).HasColumnName("each").HasMaxLength(30).IsRequired().HasDefaultValue("");
            e.Property(s => s.RecipeServings).HasColumnName("recipe_servings");
            e.Property(s => s.LinesFor).HasColumnName("lines_for").HasDefaultValue((short)0);
            e.HasMany(s => s.Lines).WithOne().HasForeignKey(l => l.SessionId).OnDelete(DeleteBehavior.Cascade);
            e.Property(s => s.StartPart).HasColumnName("start_part").HasDefaultValue((short)1);
            e.Property(s => s.PartStartedAt).HasColumnName("part_started_at");
            e.Property(s => s.State).HasColumnName("state");
            e.Property(s => s.Version).HasColumnName("version").HasDefaultValue(1L);
            e.Property(s => s.StartedBy).HasColumnName("started_by");
            e.Property(s => s.CreatedAt).HasColumnName("created_at");
            e.Property(s => s.FinishedAt).HasColumnName("finished_at");
            e.Property(s => s.MarkedCooked).HasColumnName("marked_cooked");
            e.Property(s => s.FrozenBatchId).HasColumnName("frozen_batch_id");
            e.Property(s => s.Note).HasColumnName("note").HasMaxLength(500).IsRequired().HasDefaultValue("");
            e.Property(s => s.NoteWaitsFor).HasColumnName("note_waits_for");
            // One active session per planned meal; sessions from a recipe alone have no such limit.
            e.HasIndex(s => s.MealEntryId).IsUnique().HasFilter("state = 1 AND meal_entry_id IS NOT NULL")
                .HasDatabaseName("ux_cook_sessions_active_entry");
            e.HasIndex(s => new { s.State, s.CreatedAt });
            // Deleting the recipe deletes its sessions; deleting the meal only unlinks it.
            e.HasOne<RecipeEntity>().WithMany().HasForeignKey(s => s.RecipeId).OnDelete(DeleteBehavior.Cascade);
            e.HasOne<MealEntryEntity>().WithMany().HasForeignKey(s => s.MealEntryId).OnDelete(DeleteBehavior.SetNull);
            e.HasOne<PersonEntity>().WithMany().HasForeignKey(s => s.StartedBy).OnDelete(DeleteBehavior.SetNull);
            e.HasOne<FreezerBatchEntity>().WithMany().HasForeignKey(s => s.FrozenBatchId).OnDelete(DeleteBehavior.SetNull);
            e.HasMany(s => s.Dishes).WithOne().HasForeignKey(d => d.SessionId).OnDelete(DeleteBehavior.Cascade);
            e.HasMany(s => s.Cooks).WithOne().HasForeignKey(c => c.SessionId).OnDelete(DeleteBehavior.Cascade);
            e.HasMany(s => s.Steps).WithOne().HasForeignKey(x => x.SessionId).OnDelete(DeleteBehavior.Cascade);
            e.HasMany(s => s.Ticks).WithOne().HasForeignKey(x => x.SessionId).OnDelete(DeleteBehavior.Cascade);
            e.HasMany(s => s.Timers).WithOne().HasForeignKey(x => x.SessionId).OnDelete(DeleteBehavior.Cascade);
        });

        model.Entity<CookSessionDishEntity>(e =>
        {
            e.ToTable("cook_session_dishes");
            e.HasKey(d => new { d.SessionId, d.Position });
            e.Property(d => d.SessionId).HasColumnName("session_id");
            e.Property(d => d.Position).HasColumnName("position");
            e.Property(d => d.RecipeId).HasColumnName("recipe_id");
            e.Property(d => d.Servings).HasColumnName("servings");
            e.PrimitiveCollection(d => d.Picks).HasColumnName("picks").HasColumnType("text[]");
            e.Property(d => d.WeightGrams).HasColumnName("weight_grams").HasDefaultValue(0);
            e.Property(d => d.Doneness).HasColumnName("doneness").HasDefaultValue((short)0);
            e.HasOne<RecipeEntity>().WithMany().HasForeignKey(d => d.RecipeId).OnDelete(DeleteBehavior.Cascade);
        });

        model.Entity<CookSessionCookEntity>(e =>
        {
            e.ToTable("cook_session_cooks");
            e.HasKey(c => new { c.SessionId, c.PersonId });
            e.Property(c => c.SessionId).HasColumnName("session_id");
            e.Property(c => c.PersonId).HasColumnName("person_id");
            e.Property(c => c.JoinedAt).HasColumnName("joined_at");
            e.HasOne<PersonEntity>().WithMany().HasForeignKey(c => c.PersonId).OnDelete(DeleteBehavior.Cascade);
        });

        model.Entity<CookSessionStepEntity>(e =>
        {
            e.ToTable("cook_session_steps");
            e.HasKey(s => new { s.SessionId, s.Number });
            e.Property(s => s.SessionId).HasColumnName("session_id");
            e.Property(s => s.Number).HasColumnName("number");
            e.Property(s => s.ClaimedBy).HasColumnName("claimed_by");
            e.Property(s => s.DoneBy).HasColumnName("done_by");
            e.Property(s => s.DoneAt).HasColumnName("done_at");
            e.HasOne<PersonEntity>().WithMany().HasForeignKey(s => s.ClaimedBy).OnDelete(DeleteBehavior.SetNull);
            e.HasOne<PersonEntity>().WithMany().HasForeignKey(s => s.DoneBy).OnDelete(DeleteBehavior.SetNull);
        });

        model.Entity<CookSessionTickEntity>(e =>
        {
            e.ToTable("cook_session_ticks");
            e.HasKey(t => new { t.SessionId, t.IngredientIndex });
            e.Property(t => t.SessionId).HasColumnName("session_id");
            e.Property(t => t.IngredientIndex).HasColumnName("ingredient_index");
            e.Property(t => t.PersonId).HasColumnName("person_id");
            e.Property(t => t.TickedAt).HasColumnName("ticked_at");
            e.HasOne<PersonEntity>().WithMany().HasForeignKey(t => t.PersonId).OnDelete(DeleteBehavior.SetNull);
        });

        model.Entity<CookSessionTimerEntity>(e =>
        {
            e.ToTable("cook_session_timers", t => t.HasCheckConstraint("ck_cook_session_timers_state",
                "duration_seconds BETWEEN 60 AND 86400 AND state IN (1, 2, 4) AND (state <> 1 OR ends_at IS NOT NULL)"));
            e.HasKey(t => t.Id);
            e.Property(t => t.Id).HasColumnName("id");
            e.Property(t => t.SessionId).HasColumnName("session_id");
            e.Property(t => t.StepNumber).HasColumnName("step_number");
            e.Property(t => t.Label).HasColumnName("label").HasMaxLength(40).IsRequired();
            e.Property(t => t.DurationSeconds).HasColumnName("duration_seconds");
            e.Property(t => t.AddedSeconds).HasColumnName("added_seconds");
            e.Property(t => t.State).HasColumnName("state");
            e.Property(t => t.EndsAt).HasColumnName("ends_at");
            e.Property(t => t.RemainingSeconds).HasColumnName("remaining_seconds");
            e.Property(t => t.StartedBy).HasColumnName("started_by");
            e.Property(t => t.CreatedAt).HasColumnName("created_at");
            // A step has at most one timer.
            e.HasIndex(t => new { t.SessionId, t.StepNumber }).IsUnique().HasFilter("step_number IS NOT NULL");
            e.HasOne<PersonEntity>().WithMany().HasForeignKey(t => t.StartedBy).OnDelete(DeleteBehavior.SetNull);
        });

        model.Entity<CookHelpMessageEntity>(e =>
        {
            e.ToTable("cook_help_messages", t => t.HasCheckConstraint("ck_cook_help_messages_state", "state IN (1, 2, 3)"));
            e.HasKey(m => m.Id);
            e.Property(m => m.Id).HasColumnName("id");
            e.Property(m => m.SessionId).HasColumnName("session_id");
            e.Property(m => m.PersonId).HasColumnName("person_id");
            e.Property(m => m.StepNumber).HasColumnName("step_number");
            e.Property(m => m.Question).HasColumnName("question");
            e.Property(m => m.Answer).HasColumnName("answer");
            e.Property(m => m.State).HasColumnName("state");
            e.Property(m => m.Problem).HasColumnName("problem").HasMaxLength(300).IsRequired();
            e.Property(m => m.HadPhoto).HasColumnName("had_photo");
            e.Property(m => m.SentTo).HasColumnName("sent_to").HasMaxLength(200).IsRequired();
            e.Property(m => m.AskedAt).HasColumnName("asked_at");
            // One question at a time for each person, whichever container they ask from.
            e.HasIndex(m => m.PersonId).IsUnique().HasFilter("state = 1").HasDatabaseName("ux_cook_help_messages_asking");
            e.HasIndex(m => new { m.SessionId, m.PersonId, m.AskedAt });
            e.HasOne<CookSessionEntity>().WithMany().HasForeignKey(m => m.SessionId).OnDelete(DeleteBehavior.Cascade);
            e.HasOne<PersonEntity>().WithMany().HasForeignKey(m => m.PersonId).OnDelete(DeleteBehavior.Cascade);
            e.HasMany(m => m.Drafts).WithOne().HasForeignKey(d => d.MessageId).OnDelete(DeleteBehavior.Cascade);
        });

        model.Entity<CookHelpPhotoEntity>(e =>
        {
            e.ToTable("cook_help_photos");
            e.HasKey(p => p.Id);
            e.Property(p => p.Id).HasColumnName("id");
            e.Property(p => p.SessionId).HasColumnName("session_id");
            e.Property(p => p.PersonId).HasColumnName("person_id");
            e.Property(p => p.MessageId).HasColumnName("message_id");
            e.Property(p => p.Content).HasColumnName("content");
            e.Property(p => p.Width).HasColumnName("width");
            e.Property(p => p.Height).HasColumnName("height");
            e.Property(p => p.SizeBytes).HasColumnName("size_bytes");
            e.Property(p => p.AddedAt).HasColumnName("added_at");
            // One waiting to be sent, for each person in a cook.
            e.HasIndex(p => new { p.SessionId, p.PersonId }).IsUnique().HasFilter("message_id IS NULL").HasDatabaseName("ux_cook_help_photos_waiting");
            e.HasIndex(p => p.MessageId).IsUnique();
            e.HasOne<CookSessionEntity>().WithMany().HasForeignKey(p => p.SessionId).OnDelete(DeleteBehavior.Cascade);
            e.HasOne<PersonEntity>().WithMany().HasForeignKey(p => p.PersonId).OnDelete(DeleteBehavior.Cascade);
            e.HasOne<CookHelpMessageEntity>().WithMany().HasForeignKey(p => p.MessageId).OnDelete(DeleteBehavior.Cascade);
        });

        model.Entity<CookHelpDraftEntity>(e =>
        {
            e.ToTable("cook_help_drafts", t => t.HasCheckConstraint("ck_cook_help_drafts_kind", "kind IN (1, 2) AND state BETWEEN 1 AND 5"));
            e.HasKey(d => d.Id);
            e.Property(d => d.Id).HasColumnName("id");
            e.Property(d => d.MessageId).HasColumnName("message_id");
            e.Property(d => d.Position).HasColumnName("position");
            e.Property(d => d.Kind).HasColumnName("kind");
            e.Property(d => d.Text).HasColumnName("text");
            e.Property(d => d.Minutes).HasColumnName("minutes");
            e.Property(d => d.State).HasColumnName("state");
            e.Property(d => d.Problem).HasColumnName("problem").HasMaxLength(300).IsRequired();
            e.Property(d => d.PressedAt).HasColumnName("pressed_at");
        });

        model.Entity<CookHelpUseEntity>(e =>
        {
            e.ToTable("cook_help_uses");
            e.HasKey(u => new { u.PersonId, u.Day });
            e.Property(u => u.PersonId).HasColumnName("person_id");
            e.Property(u => u.Day).HasColumnName("day");
            e.Property(u => u.Asked).HasColumnName("asked");
            e.HasOne<PersonEntity>().WithMany().HasForeignKey(u => u.PersonId).OnDelete(DeleteBehavior.Cascade);
        });

        model.Entity<ReminderTrialEntity>(e =>
        {
            e.ToTable("reminder_trial");
            e.HasKey(x => new { x.Subject, x.Kind, x.About, x.DueAt });
            e.Property(x => x.Subject).HasColumnName("subject").HasMaxLength(200);
            e.Property(x => x.Kind).HasColumnName("kind").HasMaxLength(60);
            e.Property(x => x.About).HasColumnName("about").HasMaxLength(200);
            e.Property(x => x.DueAt).HasColumnName("due_at");
            e.Property(x => x.SeenAt).HasColumnName("seen_at");
            e.Property(x => x.OldAt).HasColumnName("old_at");
            e.Property(x => x.NewAt).HasColumnName("new_at");
            e.Property(x => x.Outcome).HasColumnName("outcome");
            e.HasIndex(x => x.SeenAt);
        });

        model.Entity<MealEntryCookEntity>(e =>
        {
            e.ToTable("meal_entry_cooks");
            e.HasKey(x => new { x.EntryId, x.PersonId });
            e.Property(x => x.EntryId).HasColumnName("entry_id");
            e.Property(x => x.PersonId).HasColumnName("person_id");
            e.HasOne<PersonEntity>().WithMany().HasForeignKey(x => x.PersonId).OnDelete(DeleteBehavior.Cascade);
            e.HasIndex(x => x.PersonId);
        });

        model.Entity<MealEntryPartEntity>(e =>
        {
            e.ToTable("meal_entry_parts", t => t.HasCheckConstraint("ck_meal_entry_parts_number", "number >= 1"));
            e.HasKey(x => new { x.EntryId, x.Number });
            e.Property(x => x.EntryId).HasColumnName("entry_id");
            e.Property(x => x.Number).HasColumnName("number");
            e.Property(x => x.StartAt).HasColumnName("start_at");
            e.Property(x => x.DoneAt).HasColumnName("done_at");
            e.Property(x => x.DoneBy).HasColumnName("done_by");
            e.HasOne<MealEntryEntity>().WithMany(m => m.Parts).HasForeignKey(x => x.EntryId).OnDelete(DeleteBehavior.Cascade);
            e.HasOne<PersonEntity>().WithMany().HasForeignKey(x => x.DoneBy).OnDelete(DeleteBehavior.SetNull);
        });

        model.Entity<CookOnceEntity>(e =>
        {
            e.ToTable("cook_once", t => t.HasCheckConstraint("ck_cook_once_state", "state IN (1, 2)"));
            e.HasKey(c => new { c.LaterEntryId, c.FirstEntryId });
            e.Property(c => c.LaterEntryId).HasColumnName("later_entry_id");
            e.Property(c => c.FirstEntryId).HasColumnName("first_entry_id");
            e.Property(c => c.State).HasColumnName("state");
            e.PrimitiveCollection(c => c.Picks).HasColumnName("picks").HasColumnType("text[]");
            e.Property(c => c.SaidBy).HasColumnName("said_by").HasMaxLength(200).IsRequired();
            e.Property(c => c.SaidByPersonId).HasColumnName("said_by_person_id");
            e.HasOne<PersonRow>().WithMany().HasForeignKey(c => c.SaidByPersonId).OnDelete(DeleteBehavior.SetNull);
            e.Property(c => c.SaidAt).HasColumnName("said_at");
            // What was said goes with either meal.
            e.HasOne<MealEntryEntity>().WithMany().HasForeignKey(c => c.LaterEntryId).OnDelete(DeleteBehavior.Cascade);
            e.HasOne<MealEntryEntity>().WithMany().HasForeignKey(c => c.FirstEntryId).OnDelete(DeleteBehavior.Cascade);
        });

        model.Entity<WeekChangeEntity>(e =>
        {
            e.ToTable("week_changes", t => t.HasCheckConstraint("ck_week_changes_days", "starts BETWEEN 0 AND 6 AND was BETWEEN 0 AND 6 AND starts <> was"));
            e.HasKey(c => c.Number);
            e.Property(c => c.Number).HasColumnName("number").ValueGeneratedNever();
            e.Property(c => c.Starts).HasColumnName("starts");
            e.Property(c => c.Was).HasColumnName("was");
            e.Property(c => c.PutBack).HasColumnName("put_back");
            e.Property(c => c.ChangedBy).HasColumnName("changed_by").HasMaxLength(200).IsRequired();
            e.Property(c => c.ChangedByPersonId).HasColumnName("changed_by_person_id");
            e.HasOne<PersonRow>().WithMany().HasForeignKey(c => c.ChangedByPersonId).OnDelete(DeleteBehavior.SetNull);
            e.Property(c => c.ChangedAt).HasColumnName("changed_at");
        });

        model.Entity<WeekChangeMealEntity>(e =>
        {
            e.ToTable("week_change_meals");
            e.HasKey(m => m.EntryId);
            e.Property(m => m.EntryId).HasColumnName("entry_id").ValueGeneratedNever();
            e.Property(m => m.Date).HasColumnName("date");
            e.Property(m => m.Before).HasColumnName("before");
            e.Property(m => m.Given).HasColumnName("given");
            e.HasOne<MealEntryEntity>().WithOne().HasForeignKey<WeekChangeMealEntity>(m => m.EntryId).OnDelete(DeleteBehavior.Cascade);
        });

        model.Entity<SentChangeEntity>(e =>
        {
            e.ToTable("sent_changes");
            e.HasKey(c => c.Id);
            e.Property(c => c.Id).HasColumnName("id").ValueGeneratedNever();
            e.Property(c => c.ReceivedAt).HasColumnName("received_at");
            e.HasIndex(c => c.ReceivedAt).HasDatabaseName("ix_sent_changes_received_at");
        });

        model.Entity<KitchenTimerEntity>(e =>
        {
            e.ToTable("kitchen_timers", t => t.HasCheckConstraint("ck_kitchen_timers_state",
                "duration_seconds BETWEEN 1 AND 86400 AND state IN (1, 2, 4) AND (state <> 1 OR ends_at IS NOT NULL)"));
            e.HasKey(t => t.Id);
            e.Property(t => t.Id).HasColumnName("id");
            e.Property(t => t.Label).HasColumnName("label").HasMaxLength(40).IsRequired();
            e.Property(t => t.CookSessionId).HasColumnName("cook_session_id");
            e.Property(t => t.DurationSeconds).HasColumnName("duration_seconds");
            e.Property(t => t.State).HasColumnName("state");
            e.Property(t => t.StartedAt).HasColumnName("started_at");
            e.Property(t => t.EndsAt).HasColumnName("ends_at");
            e.Property(t => t.PausedRemainingSeconds).HasColumnName("paused_remaining_seconds");
            e.Property(t => t.CreatedBy).HasColumnName("created_by");
            e.Property(t => t.CreatedAt).HasColumnName("created_at");
            e.Property(t => t.UpdatedAt).HasColumnName("updated_at");
            // Lists read the timers that aren't dismissed; the stamp reads the latest change.
            e.HasIndex(t => t.State);
            e.HasIndex(t => t.UpdatedAt);
            e.HasOne<CookSessionEntity>().WithMany().HasForeignKey(t => t.CookSessionId).OnDelete(DeleteBehavior.SetNull);
            e.HasOne<PersonEntity>().WithMany().HasForeignKey(t => t.CreatedBy).OnDelete(DeleteBehavior.SetNull);
        });
    }

    /// <summary>A line of a meal: what it is, how much, and which part it's for. The newer columns say nothing until they're used, so an older Mise can write a line too.</summary>
    private static void LineColumns<T>(Microsoft.EntityFrameworkCore.Metadata.Builders.EntityTypeBuilder<T> e) where T : LineOfMeal
    {
        e.Property(t => t.Position).HasColumnName("position");
        e.Property(t => t.Quantity).HasColumnName("quantity").HasPrecision(12, 4);
        e.Property(t => t.Unit).HasColumnName("unit").HasMaxLength(32).IsRequired();
        e.Property(t => t.Name).HasColumnName("name").HasMaxLength(200).IsRequired();
        e.Property(t => t.Note).HasColumnName("note").HasMaxLength(500).IsRequired();
        e.Property(t => t.OriginalText).HasColumnName("original_text").HasMaxLength(500).IsRequired();
        e.Property(t => t.SecondQuantity).HasColumnName("second_quantity").HasPrecision(12, 4);
        e.Property(t => t.SecondUnit).HasColumnName("second_unit").HasMaxLength(32).IsRequired().HasDefaultValue("");
        e.Property(t => t.Part).HasColumnName("part").HasDefaultValue((short)0);
        e.Property(t => t.Word).HasColumnName("word").HasMaxLength(40).IsRequired().HasDefaultValue("");
        e.Property(t => t.AtTable).HasColumnName("at_table").HasDefaultValue(false);
        e.Property(t => t.RecipeId).HasColumnName("recipe_id");
        e.Property(t => t.Make).HasColumnName("make").HasDefaultValue(false);
        e.HasOne(t => t.Recipe).WithMany().HasForeignKey(t => t.RecipeId).OnDelete(DeleteBehavior.SetNull);
    }
}
