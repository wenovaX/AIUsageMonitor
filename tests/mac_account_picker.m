// Run on a Mac desktop with the AppKit SDK. No CLI, live profiles or network needed.
#import "../Platforms/MacCatalyst/ProjectSheet.m"
#import "../Platforms/MacCatalyst/AccountSheet.m"

static NSDictionary *ReadJSON(NSString *path) {
    return [NSJSONSerialization JSONObjectWithData:[NSData dataWithContentsOfFile:path] options:0 error:nil];
}

static void Snapshot(NSView *v, NSString *name) {
    NSString *root=NSProcessInfo.processInfo.environment[@"PICKER_QA_OUT"];
    if (!root) return;
    NSBitmapImageRep *bmp=[v bitmapImageRepForCachingDisplayInRect:v.bounds];
    [v cacheDisplayInRect:v.bounds toBitmapImageRep:bmp];
    [[bmp representationUsingType:NSBitmapImageFileTypePNG properties:@{}]
        writeToFile:[root stringByAppendingPathComponent:name] atomically:YES];
}

static void Test(BOOL light) {
    NSString *lang=light?@"en":@"ko", *theme=light?@"light":@"dark";
    NSMutableDictionary *options=[ReadJSON(@"Resources/Themes/base.json")[theme] mutableCopy];
    [options addEntriesFromDictionary:ReadJSON(@"Resources/Themes/mac.json")[theme]];
    NSDictionary *strings=ReadJSON([NSString stringWithFormat:@"Resources/Strings/%@.json",lang]);
    [options addEntriesFromDictionary:@{@"light":light?@"1":@"0", @"title":strings[@"picker.title"],
        @"context":strings[@"projects.quick"], @"all":strings[@"workspace.filter_all"],
        @"search":strings[@"picker.search"], @"empty":strings[@"workspace.no_results"],
        @"cancel":strings[@"common.cancel"], @"clear":strings[@"picker.clear"]}];
    NSMutableArray *rows=[NSMutableArray array];
    for (int i=0;i<16;i++) {
        BOOL codex=i%2==0;
        NSString *plan= i%3 ? @"Free":@"ProLite";
        NSDictionary *shortQ=@{@"Period":@"5h",@"Time":light?@"2h left":@"2시간 후",@"Remaining":@"34%",
            @"Fraction":@.34,@"Ink":options[@"GaugeFillMedium"]};
        NSDictionary *longQ=@{@"Period":strings[@"codex.weekly"],@"Time":light?@"4d left":@"4일 후",@"Remaining":@"88%",
            @"Fraction":@.88,@"Ink":options[@"GaugeFillLong"]};
        [rows addObject:@{@"Provider":codex?@"Codex":@"Antigravity",
            @"Name":i==0 ? @"A very long account name to check both ends of the field" : @"Studio",
            @"Email":[NSString stringWithFormat:@"development.team.%02d@example.invalid",i],
            @"Plan": i%3 ? @"Free":@"Pro Lite", @"PlanSurface":options[[NSString stringWithFormat:@"Plan%@Surface",plan]],
            @"PlanText":options[[NSString stringWithFormat:@"Plan%@Text",plan]],@"Busy":@(i==2),
            @"Status": i==2?strings[@"picker.busy"]:@"",@"Meters":codex?@[shortQ,longQ]:@[longQ]}];
    }
    options[@"rows"]=[[NSString alloc] initWithData:[NSJSONSerialization dataWithJSONObject:rows options:0 error:nil]
        encoding:NSUTF8StringEncoding];
    NSWindow *host=[[NSWindow alloc] initWithContentRect:NSMakeRect(0,0,light?780:1024,light?610:768)
        styleMask:NSWindowStyleMaskTitled backing:NSBackingStoreBuffered defer:NO];
    AUMAccountSheet *sheet=[AUMAccountSheet new];
    [sheet show:host options:options];
    assert(sheet.cards.count==16 && !sheet.cards[2].enabled);
    assert(NSWidth(sheet.panel.frame)<=NSWidth(host.contentLayoutRect));
    assert(NSHeight(sheet.panel.frame)<=NSHeight(host.contentLayoutRect));
    for (NSView *card in sheet.cards) {
        assert(NSContainsRect(sheet.list.documentView.bounds,card.frame));
        if (NSIntersectsRect(sheet.list.documentVisibleRect,card.frame))
            assert(NSContainsRect(sheet.list.documentVisibleRect,card.frame));
    }
    [sheet.panel.contentView layoutSubtreeIfNeeded];
    Snapshot(sheet.panel.contentView,[lang stringByAppendingString:@".png"]);
    sheet.filter.selectedSegment=2;
    [sheet rebuild:nil];
    assert(sheet.cards.count==8 && sheet.cards.firstObject.tag==1 && sheet.cards.lastObject.tag==15);
    sheet.search.stringValue=@"AGY 15";
    [sheet rebuild:nil];
    assert(sheet.cards.count==1 && sheet.cards.firstObject.tag==15);
    sheet.search.stringValue=@"no results";
    [sheet rebuild:nil];
    assert(!sheet.cards.count);
    [sheet reset:nil];
    assert(sheet.cards.count==16 && sheet.cursor<0);
    [host endSheet:sheet.panel];
}
int main(void) {
    @autoreleasepool {
        [NSApplication sharedApplication];
        Test(NO);
        Test(YES);
        puts("PASS account cards: layout, disabled, duplicate names, provider, combined search, original identity and reset");
    }
}
