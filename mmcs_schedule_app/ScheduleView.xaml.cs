using API;
using System.Collections.ObjectModel;
using System.ComponentModel;

namespace mmcs_schedule_app;

public class LessonItem : INotifyPropertyChanged
{
    private bool isCurrent;

    public string Time { get; set; }
    public string Name { get; set; }
    public string Notes { get; set; }
    public string Room { get; set; }
    public string Who { get; set; }
    public TimeOfLesson Timeslot { get; set; }
    public (Lesson, List<Curriculum>, List<TechGroup>) TeacherData { get; }
    public (Lesson, List<Curriculum>) StudentData { get; }

    public bool HasNotes => Notes.Length > 0;
    public bool HasRoom => Room.Length > 0;

    /// <summary>
    /// Whether the lesson is going on right now
    /// </summary>
    public bool IsCurrent
    {
        get => isCurrent;
        set
        {
            if (isCurrent != value)
            {
                isCurrent = value;
                PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(IsCurrent)));
            }
        }
    }

    public event PropertyChangedEventHandler? PropertyChanged;

    public LessonItem(string time, string name, string notes, string room, string who,
        TimeOfLesson timeslot, (Lesson, List<Curriculum>, List<TechGroup>) teacherData)
    {
        Time = time;
        Name = name;
        Notes = notes;
        Room = room;
        Who = who;
        Timeslot = timeslot;
        TeacherData = teacherData;
    }
    public LessonItem(string time, string name, string notes, string room, string who,
        TimeOfLesson timeslot, (Lesson, List<Curriculum>) studentData)
    {
        Time = time;
        Name = name;
        Notes = notes;
        Room = room;
        Who = who;
        Timeslot = timeslot;
        StudentData = studentData;
    }
}

public class DayGroup(int day, string title, IEnumerable<LessonItem> lessons)
    : List<LessonItem>(lessons), INotifyPropertyChanged
{
    private bool isToday;

    /// <summary>
    /// 0..6 = пн..вс
    /// </summary>
    public int Day { get; } = day;

    public string Title { get; } = char.ToUpper(title[0]) + title[1..];

    public bool IsToday
    {
        get => isToday;
        set
        {
            if (isToday != value)
            {
                isToday = value;
                PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(IsToday)));
            }
        }
    }

    public event PropertyChangedEventHandler? PropertyChanged;
}

public partial class ScheduleView
{
    private Week currentWeek = new();

    private readonly Week selectedWeek = new() { Type = WeekType.Current };

    private List<LessonItem> allLessons = [];

    private readonly IDispatcherTimer clock;

    public ObservableCollection<DayGroup> GroupedLessons { get; } = [];

    private readonly List<string> dayNames;

    private readonly User.UserInfo userInfo;
    private readonly int userId; // teacherId or groupid

    private bool isScheduleLoaded;
    private bool isLoading;

    // Static cache for day names
    private static List<string>? _cachedDayNames;

    public static string GetDayName(int dayIndex)
    {
        _cachedDayNames ??= [.. new System.Globalization.CultureInfo("ru-RU").DateTimeFormat.DayNames];
        return _cachedDayNames[(dayIndex + 1) % 7];
    }

    public ScheduleView(User.UserInfo info, int id, string header, bool isFromModal = false)
    {
        InitializeComponent();
        userInfo = info;
        userId = id;
        Title = header;

        if (isFromModal)
        {
            ToolbarItems.RemoveAt(1); // Remove Exit button
        }

        //Gets russian day names, possible to use CurrentInfo, but app has no localization,
        //so no reason for that
        dayNames = [.. new System.Globalization.CultureInfo("ru-RU").DateTimeFormat.DayNames];

        clock = Dispatcher.CreateTimer();
        clock.Interval = TimeSpan.FromSeconds(30);
        clock.Tick += (_, _) => UpdateCurrentLessons();

        //Must be at the end!!!
        BindingContext = this;
    }

    protected override void OnAppearing()
    {
        base.OnAppearing();
        clock.Start();
        UpdateCurrentLessons();
        _ = this.RunSafelyAsync(LoadScheduleAsync);
    }

    protected override void OnDisappearing()
    {
        base.OnDisappearing();
        clock.Stop();
    }

    private void Banner_RetryClicked(object? sender, EventArgs e)
    {
        _ = this.RunSafelyAsync(LoadScheduleAsync);
    }

    private async Task LoadScheduleAsync()
    {
        if (isScheduleLoaded || isLoading)
        {
            return;
        }

        isLoading = true;
        LoadingIndicator.IsRunning = LoadingIndicator.IsVisible = true;
        try
        {
            SchRequests.FetchInfo info = new();
            currentWeek = await WeekMethods.RequestCurrentWeekAsync(info);
            allLessons = userInfo switch
            {
                User.UserInfo.Teacher => ToLessonItems(
                    await TeacherMethods.RequestWeekScheduleAsync(userId, info), false),
                User.UserInfo.Room => ToLessonItems(
                    await RoomMethods.RequestWeekScheduleAsync(userId, info), true),
                _ => await RequestStudentLessonsAsync(info)
            };
            UpdateGroupedLessons();
            isScheduleLoaded = info.StaleSince is null;
            Banner.ShowStale(info, true);
        }
        catch (SchRequests.ScheduleUnavailableException)
        {
            Banner.ShowError(true);
        }
        finally
        {
            LoadingIndicator.IsRunning = LoadingIndicator.IsVisible = false;
            isLoading = false;
        }
    }

    private static List<LessonItem> ToLessonItems(
        List<(Lesson, List<Curriculum>, List<TechGroup>)> schedule, bool forRoom)
    {
        List<LessonItem> lessons = [];
        foreach ((Lesson, List<Curriculum>, List<TechGroup>) lessonData in schedule)
        {
            TimeOfLesson slot = TimeOfLesson.Parse(lessonData.Item1.Timeslot);
            List<string> groups = GroupsSummary(lessonData.Item3);
            string people = forRoom
                ? TeachersLine(lessonData.Item2.Select(c => c.TeacherName))
                : string.Join(", ", groups);
            lessons.Add(new LessonItem(
                slot.ToString(),
                string.Join("\n", DistinctSorted(lessonData.Item2.Select(c => c.SubjectName))),
                JoinLines(lessonData.Item1.Info, people, slot.WeekName),
                forRoom
                    ? string.Join("\n", groups)
                    : RoomsColumn(lessonData.Item2),
                string.Join("\n", lessonData.Item3.Select(
                    g => $"• {StuDegreeShort(g.Degree)} {g.GradeNumber}.{g.GroupNumber}")),
                slot,
                lessonData));
        }
        return lessons;
    }

    /// <summary>
    /// The groups of a lesson in a short form, sorted alphabetically: up to two groups in full
    /// ("Бак-2 ФИИТ-3"), else up to two programs ("Бак-2 ФИИТ"), else, if all groups are of one course,
    /// the course and the number of groups ("Бак-1 (5)"), else "...".
    /// </summary>
    private static List<string> GroupsSummary(List<TechGroup> groups)
    {
        List<string> names = DistinctSorted(groups.Select(MainPage.GroupShortName));
        if (names.Count <= 2)
        {
            return names;
        }

        List<string> programs = DistinctSorted(groups.Select(MainPage.GroupProgramName));
        if (programs.Count <= 2)
        {
            return programs;
        }

        List<string> courses = DistinctSorted(groups.Select(MainPage.GroupCourseName));
        return courses.Count == 1 ? [$"{courses[0]} ({names.Count})"] : ["..."];
    }

    /// <summary>
    /// The teachers of a lesson in one line, sorted: the full name of a single teacher or the short
    /// names ("Муленко В. П.") of several
    /// </summary>
    private static string TeachersLine(IEnumerable<string> names)
    {
        List<string> teachers = DistinctSorted(names.Where(name => !string.IsNullOrWhiteSpace(name)));
        return string.Join(", ", teachers.Count > 1 ? teachers.Select(MainPage.TeacherTitle) : teachers);
    }

    /// <summary>
    /// Rooms for the narrow right column of a teacher or student schedule: the distinct rooms sorted
    /// alphabetically, or "..." if there are more than two of them.
    /// </summary>
    private static string RoomsColumn(IEnumerable<Curriculum> curricula)
    {
        List<string> rooms = DistinctSorted(curricula.Select(c => c.RoomName).Where(name => name != ""));
        return rooms.Count > 2 ? "..." : string.Join("\n", rooms);
    }

    private static string JoinLines(params string[] lines)
    {
        return string.Join("\n", lines.Where(line => !string.IsNullOrEmpty(line)));
    }

    private static List<string> DistinctSorted(IEnumerable<string> values)
    {
        return [.. values.Distinct().Order(StringComparer.OrdinalIgnoreCase)];
    }

    private async Task<List<LessonItem>> RequestStudentLessonsAsync(SchRequests.FetchInfo info)
    {
        List<LessonItem> lessons = [];
        //Go thought list of lessons (present timeslots for group)
        foreach ((Lesson, List<Curriculum>) lessonData
            in await StudentMethods.RequestWeekScheduleAsync(userId, info))
        {
            TimeOfLesson slot = TimeOfLesson.Parse(lessonData.Item1.Timeslot);
            //Go thought list of Curriculums (present subj for timeslot)
            foreach (Curriculum curriculum
                in lessonData.Item2.ToLookup(c => c.SubjectId).Select(bySubject => bySubject.First()))
            {
                List<Curriculum> subjectCurricula =
                    [.. lessonData.Item2.Where(c => c.SubjectId == curriculum.SubjectId)];

                lessons.Add(new LessonItem(
                    slot.ToString(),
                    curriculum.SubjectName,
                    JoinLines(
                        lessonData.Item1.Info,
                        TeachersLine(subjectCurricula.Select(c => c.TeacherName)),
                        slot.WeekName),
                    RoomsColumn(subjectCurricula),
                    string.Join("\n", subjectCurricula.Select(c => $"• {c.TeacherName}\n  {c.RoomName}")),
                    slot,
                    (lessonData.Item1, subjectCurricula)));
            }
        }
        return lessons;
    }

    private void UpdateGroupedLessons()
    {
        GroupedLessons.Clear();

        foreach (IGrouping<int, LessonItem> dayLessons in allLessons
            .Where(l => IsOnSelectedWeek(l.Timeslot.Week))
            .OrderBy(l => l.Timeslot.Day)
            .ThenBy(l => l.Timeslot.StartHour * 60 + l.Timeslot.StartMinute)
            .ThenBy(l => l.Timeslot.Week)
            .GroupBy(l => l.Timeslot.Day))
        {
            GroupedLessons.Add(new DayGroup(dayLessons.Key, dayNames[(dayLessons.Key + 1) % 7], dayLessons));
        }
        UpdateCurrentLessons();
    }

    private void UpdateCurrentLessons()
    {
        DateTime moscowNow = WeekMethods.MoscowNow;
        foreach (LessonItem lesson in allLessons)
        {
            lesson.IsCurrent = lesson.Timeslot.IsRunningAt(moscowNow, currentWeek.Type);
        }

        int today = WeekMethods.DayOfWeekIndex(moscowNow);
        foreach (DayGroup group in GroupedLessons)
        {
            group.IsToday = group.Day == today;
        }
    }

    private bool IsOnSelectedWeek(int lessonWeek)
    {
        return selectedWeek.Type == WeekType.Full
            || lessonWeek == -1
            || (selectedWeek.Type == WeekType.Current && lessonWeek == (int)currentWeek.Type)
            || (selectedWeek.Type != WeekType.Current && lessonWeek == (int)selectedWeek.Type);
    }

    public static string StuDegreeShort(string degree)
    {
        return degree switch
        {
            "bachelor" => "бак.",
            "master" => "маг.",
            "specialist" => "спец.",
            "postgraduate" => "асп.",
            _ => "н/д"
        };
    }

    private void OnExitClicked(object sender, EventArgs e)
    {
        _ = this.RunSafelyAsync(async () =>
        {
            Navigation.InsertPageBefore(new MainPage(), this);
            await Navigation.PopAsync();
        });
    }

    private void OnChangeWeekClicked(object sender, EventArgs e)
    {
        _ = this.RunSafelyAsync(ChangeWeekAsync);
    }

    private async Task ChangeWeekAsync()
    {
        string[] filterOptions =
            ["Текущая неделя", "Только верхняя", "Только нижняя", "Полное расписание"];
        string action = await DisplayActionSheetAsync("Выберите тип недели", "Отмена", null,
            [.. filterOptions.Select(
                o => FilterTextToWeek(o) == selectedWeek.Type ? $"◉ {o}" : $"○ {o}")]);

        if (action != null && action != "Отмена")
        {
            selectedWeek.Type = FilterTextToWeek(action.TrimStart('○', '◉', ' '));

            UpdateGroupedLessons();
        }
    }

    private static WeekType FilterTextToWeek(string action)
    {
        return action switch
        {
            "Текущая неделя" => WeekType.Current,
            "Только верхняя" => WeekType.Upper,
            "Только нижняя" => WeekType.Lower,
            "Полное расписание" => WeekType.Full,
            _ => WeekType.Current
        };
    }

    private void OnListItemTapped(object sender, ItemTappedEventArgs e)
    {
        ((ListView)sender).SelectedItem = null;
        LessonItem item = (LessonItem)e.Item;
        _ = this.RunSafelyAsync(() => ShowLessonDetailAsync(item));
    }

    private async Task ShowLessonDetailAsync(LessonItem item)
    {

        LessonDetailPage detailPage;

        bool listsGroups = userInfo is User.UserInfo.Teacher or User.UserInfo.Room;
        if (listsGroups && item.TeacherData.Item1 != null)
        {
            detailPage = new LessonDetailPage(item.Name, item.Timeslot, item.TeacherData.Item1.Info,
                item.TeacherData.Item3, item.TeacherData.Item2, userInfo == User.UserInfo.Room, Navigation);
        }
        else if (!listsGroups && item.StudentData.Item1 != null)
        {
            detailPage = new LessonDetailPage(item.Name, item.Timeslot, item.StudentData.Item1.Info,
                item.StudentData.Item2, Navigation);
        }
        else
        {
            return;
        }

        await Navigation.PushModalAsync(detailPage);
    }
}
