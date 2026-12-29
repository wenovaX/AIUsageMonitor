// Included only in the Personal AppKit helper. The monitor validates paths
// and records launch history only after a successful spawn.
#import "ProjectStyle.h"

@interface AUMProjectSheet : NSObject
@property(nonatomic, strong) NSPanel *panel;
@property NSUInteger recentCount;
@property(nonatomic, weak) NSWindow *host;
@property(nonatomic, copy) NSDictionary<NSString *, NSString *> *text;
@property(nonatomic, strong) NSMutableArray<NSArray<NSString *> *> *recent;
@property(nonatomic, strong) NSMutableArray<NSString *> *folders, *forgotten;
@property(nonatomic, strong) NSButton *run, *addFolder;
@property(nonatomic, copy) NSString *mode, *selected;
@property(nonatomic, strong) NSTextField *name, *note;
@property(nonatomic, strong) NSPopUpButton *badge;
@property(nonatomic, strong) NSTextField *hint;
@property(nonatomic, strong) AUMSheetTheme *theme;
@property(nonatomic, strong) AUMProjectCanvas *body;
@property(nonatomic, strong) NSScrollView *foldersView;
@end

@implementation AUMProjectSheet

static const CGFloat SheetWidth = 552, Inset = 24, RowHeight = 49;
static const CGFloat ContentWidth = SheetWidth - 2 * Inset;

static NSTextField *Label(NSView *parent, NSString *text, NSRect frame, CGFloat size, BOOL bold, NSColor *color) {
    NSTextField *label = [NSTextField labelWithString:text];
    label.frame = frame;
    label.font = [NSFont systemFontOfSize:size weight:bold ? NSFontWeightSemibold : NSFontWeightRegular];
    label.textColor = color;
    label.lineBreakMode = NSLineBreakByTruncatingMiddle;
    [parent addSubview:label];
    return label;
}

- (NSButton *)button:(NSString *)key style:(AUMButtonStyle)style icon:(NSString *)icon
              frame:(NSRect)frame action:(SEL)action {
    AUMProjectButton *b = [[AUMProjectButton alloc] initWithFrame:frame];
    b.theme = self.theme; b.style = style; b.symbol = icon;
    b.target = self; b.action = action;
    b.bordered = NO;
    b.identifier = key;
    b.title = style == AUMClose || style == AUMIcon || style == AUMRow ? @"" : self.text[key];
    b.accessibilityLabel = self.text[key];
    if (style != AUMRow && style != AUMIcon) [self.body addSubview:b];
    return b;
}

- (NSScrollView *)list:(BOOL)projects frame:(NSRect)frame {
    AUMSheetTheme *t = self.theme;
    NSScrollView *list = [[NSScrollView alloc] initWithFrame:frame];
    list.hasVerticalScroller = YES;
    list.autohidesScrollers = YES;
    list.drawsBackground = NO;
    list.wantsLayer = YES;
    list.layer.cornerRadius = 13;
    list.layer.masksToBounds = YES;
    list.layer.backgroundColor = Alpha(t.surface,.78).CGColor;
    list.layer.borderWidth = 1;
    list.layer.borderColor = Alpha(t.outline,.68).CGColor;
    [self.body addSubview:list];

    NSUInteger count = projects ? self.recent.count : self.folders.count;
    CGFloat width = list.contentSize.width, height = count * RowHeight + 8;
    NSView *rows = [[NSView alloc] initWithFrame:NSMakeRect(0,0,width,height)];
    CGFloat offset = 0;
    for (NSUInteger i=0; i<count; i++) {
        NSString *path = projects ? [self.recent[i] objectAtIndex:1] : self.folders[i];
        BOOL selected = projects && [self.selected isEqual:self.recent[i].firstObject];
        BOOL removable = projects ? i < self.recentCount : i != 0 || self.name != nil;
        NSRect rect = NSMakeRect(5,height-4-(i+1)*RowHeight,width-10,RowHeight-2);
        NSView *row = [[NSView alloc] initWithFrame:rect];
        [rows addSubview:row];
        if (selected) {
            row.wantsLayer = YES;
            row.layer.cornerRadius = 9;
            row.layer.backgroundColor = Alpha(t.accent,t.light?.13:.15).CGColor;
            offset = MAX(0, (i+1)*RowHeight + 8 - list.contentSize.height);
        }
        NSString *icon = projects ? (i < self.recentCount ? @"clock" : @"square.stack") :
            (i == 0 ? @"folder.fill" : @"folder");
        NSImageView *image = [NSImageView imageViewWithImage:[NSImage imageWithSystemSymbolName:icon accessibilityDescription:nil]];
        image.frame = NSMakeRect(12,13,21,21);
        image.contentTintColor = selected || !projects ? t.accent : t.muted;
        [row addSubview:image];
        NSString *display = projects ? (self.recent[i].count > 2 ?
            self.recent[i][2].stringByAbbreviatingWithTildeInPath : self.text[@"empty"]) : path.stringByAbbreviatingWithTildeInPath;
        if ([self.text[@"anonymous"] boolValue]) {
            if (projects && self.recent[i].count > 2) display = [self.recent[i][2] lastPathComponent];
            if (!projects) display = @"…";
        }
        CGFloat length = NSWidth(rect) - (removable ? 88 : 57);
        Label(row,projects ? path : path.lastPathComponent,NSMakeRect(45,24,length,18),13,YES,selected?t.accent:t.title);
        Label(row,display,NSMakeRect(45,6,length,16),12,NO,t.muted);
        row.toolTip = display;
        if (projects) {
            NSButton *hit = [self button:@"projects" style:AUMRow icon:nil frame:row.bounds action:@selector(select:)];
            hit.tag = i;
            hit.toolTip = display;
            hit.accessibilityLabel = [NSString stringWithFormat:@"%@, %@",path,display];
            [row addSubview:hit];
        }
        if (removable) {
            NSString *key = projects ? @"forget" : @"remove";
            NSButton *remove = [self button:key style:AUMIcon icon:projects?@"x":@"-"
                frame:NSMakeRect(NSWidth(rect)-38,9,29,29) action:projects?@selector(forgetProject:):@selector(remove:)];
            remove.tag = i;
            remove.toolTip = projects ? self.text[@"forgetHint"] : self.text[key];
            remove.accessibilityLabel = [NSString stringWithFormat:@"%@ %@",self.text[key],path.lastPathComponent];
            [row addSubview:remove];
        }
    }
    list.documentView = rows;
    [rows scrollPoint:NSMakePoint(0,height-list.contentSize.height-offset)];
    return list;
}

- (void)reload {
    AUMSheetTheme *t = self.theme;
    BOOL browse = [self.mode isEqual:@"recent"], quick = [self.mode isEqual:@"quick"];
    BOOL edit = [self.mode isEqual:@"edit"], form = edit || [self.mode isEqual:@"create"];
    BOOL empty = browse && !self.recent.count;
    CGFloat available = MAX(360, NSHeight(self.host.contentLayoutRect)-20);
    CGFloat fixed = form ? 337 : 232;
    CGFloat rows = MIN(3, MIN(self.folders.count, MAX(1, floor((available-fixed-8)/RowHeight))));
    CGFloat fh = rows ? rows * RowHeight + 8 : 0;
    CGFloat height = browse ? (empty ? 376 : 212 + MIN(4,self.recent.count)*RowHeight)
        : (quick ? 250 : fixed + fh);
    BOOL attached = self.panel.sheetParent != nil;
    NSRect frame = self.panel.frame;
    frame.origin.y += frame.size.height - height;
    frame.size.height = height;
    [self.panel setFrame:frame display:NO];
    self.body = [[AUMProjectCanvas alloc] initWithFrame:NSMakeRect(0,0,SheetWidth,height)];
    self.body.theme = t;
    self.body.empty = empty;
    self.panel.contentView = self.body;
    self.run = self.addFolder = nil;
    self.hint = nil;
    self.foldersView = nil;
    Label(self.body,self.text[@"title"],NSMakeRect(82,height-47,390,27),20,YES,t.title);
    Label(self.body,self.text[@"account"],NSMakeRect(82,height-68,390,19),13,NO,t.body);
    NSButton *cancel = [self button:@"cancel" style:AUMClose icon:@"x"
        frame:NSMakeRect(SheetWidth-Inset-30,height-59,30,30) action:@selector(finish:)];
    cancel.keyEquivalent = @"\033";
    cancel.toolTip = self.text[@"cancel"];
    CGFloat top = height-90;
    if (browse) {
        if (empty) {
            Label(self.body,self.text[@"start"],NSMakeRect(Inset,133,ContentWidth,28),20,YES,t.title).alignment = NSTextAlignmentCenter;
            Label(self.body,self.text[@"choose"],NSMakeRect(Inset,106,ContentWidth,21),14,NO,t.body).alignment = NSTextAlignmentCenter;
        } else {
            Label(self.body,self.text[self.recentCount == self.recent.count ? @"projects" : @"saved"],NSMakeRect(Inset+2,top-23,300,20),14,YES,t.body);
            [self list:YES frame:NSMakeRect(Inset,83,ContentWidth,top-115)];
        }
        [self button:@"quick" style:AUMPrimary icon:@"play" frame:NSMakeRect(72,24,196,42) action:@selector(quick:)];
        [self button:@"add" style:AUMSecondary icon:@"+" frame:NSMakeRect(284,24,196,42) action:@selector(create:)];
    } else {
        BOOL back = [self.text[@"mode"] isEqual:@"recent"];
        if (back)
            [self button:@"back" style:AUMSecondary icon:nil frame:NSMakeRect(435,top-29,92,29) action:@selector(back:)];
        if (form) {
            Label(self.body,self.text[@"name"],NSMakeRect(Inset,top-24,330,21),14,YES,t.title);
            if (!self.name) {
                self.name = [NSTextField textFieldWithString:self.recent.firstObject.count && edit ? self.recent.firstObject[1] : @""];
                self.note = [NSTextField textFieldWithString:self.text[@"description"]];
                self.badge = [[NSPopUpButton alloc] initWithFrame:NSZeroRect pullsDown:NO];
                [self.badge addItemsWithTitles:@[@"✦",@"◆",@"●",@"▲",@"♥"]];
                [self.badge selectItemAtIndex:self.text[@"badge"].integerValue];
                self.badge.accessibilityLabel = self.text[@"style"];
                self.badge.toolTip = self.text[@"style"];
                self.name.placeholderString = self.text[@"name"];
                self.note.placeholderString = self.text[@"note"];
                for (NSTextField *field in @[self.name,self.note]) {
                    field.accessibilityLabel = field.placeholderString;
                    field.font = [NSFont systemFontOfSize:14];
                    field.bezelStyle = NSTextFieldRoundedBezel;
                    field.usesSingleLineMode = YES;
                }
            }
            self.name.frame = NSMakeRect(Inset,top-70,420,31);
            self.badge.frame = NSMakeRect(450,top-69,79,30);
            self.note.frame = NSMakeRect(Inset,top-110,ContentWidth,31);
            [self.body addSubview:self.name]; [self.body addSubview:self.note]; [self.body addSubview:self.badge];
            top -= 126;
        } else {
            NSString *title = quick ? self.text[@"quick"] : self.recent[[self.recent indexOfObjectPassingTest:
                ^BOOL(NSArray *row, NSUInteger idx, BOOL *stop) { return [row.firstObject isEqual:self.selected]; }]][1];
            Label(self.body,title,NSMakeRect(Inset,top-27,399,26),18,YES,t.title);
            top -= 40;
        }
        if (!quick) {
            NSString *title = self.folders.count ? [NSString stringWithFormat:@"%@   %lu / %@",self.text[@"folders"],
                (unsigned long)self.folders.count,self.text[@"limit"]] : self.text[@"empty"];
            Label(self.body,title,NSMakeRect(Inset+2,top-25,340,20),14,YES,t.body);
            if (form || self.folders.count) {
                self.addFolder = [self button:@"extra" style:AUMSecondary icon:@"+"
                    frame:NSMakeRect(SheetWidth-Inset-148,top-30,148,30) action:@selector(pick:)];
                self.addFolder.enabled = self.folders.count < (NSUInteger)self.text[@"limit"].integerValue;
            }
            if (fh) self.foldersView = [self list:NO frame:NSMakeRect(Inset,top-39-fh,ContentWidth,fh)];
        }
        NSString *hint = quick ? @"scratch" : !fh ? (form ? @"optional" : @"private") :
            edit ? @"shared" : self.folders.count>1 ? @"multiple" : @"hint";
        NSString *copy = self.text[hint];
        if (!edit && self.folders.count > 1)
            copy = [copy stringByAppendingFormat:@"\n%@", self.text[@"accountExtras"]];
        self.hint = [NSTextField wrappingLabelWithString:copy];
        self.hint.font = [NSFont systemFontOfSize:13];
        self.hint.lineBreakMode = NSLineBreakByWordWrapping;
        self.hint.textColor = t.body;
        self.hint.frame = NSMakeRect(Inset+1,14,327,52);
        [self.body addSubview:self.hint];
        self.run = [self button:edit ? @"save" : form ? @"create" : @"run" style:AUMPrimary icon:edit ? nil : @"play"
            frame:NSMakeRect(SheetWidth-Inset-166,23,166,42) action:@selector(finish:)];
        self.run.keyEquivalent = @"\r";
        if (form) [self.panel makeFirstResponder:self.name];
    }
    [self.panel recalculateKeyViewLoop];
    if (attached && !NSWorkspace.sharedWorkspace.accessibilityDisplayShouldReduceMotion) {
        self.body.alphaValue = .62;
        [NSAnimationContext runAnimationGroup:^(NSAnimationContext *context) {
            context.duration = .14;
            self.body.animator.alphaValue = 1;
        } completionHandler:nil];
    }
}

- (void)select:(NSButton *)button {
    NSArray *row = self.recent[button.tag];
    self.mode = @"launch";
    self.selected = row.firstObject;
    self.folders = [[row subarrayWithRange:NSMakeRange(2,row.count-2)] mutableCopy];
    [self reload];
}
- (void)quick:(id)sender { self.mode = @"quick"; [self reload]; }
- (void)create:(id)sender { self.mode = @"create"; [self reload]; }
- (void)back:(id)sender {
    self.name = self.note = nil; self.badge = nil;
    self.folders = [NSMutableArray array]; self.selected = nil;
    self.mode = @"recent"; [self reload];
}
- (void)remove:(NSButton *)button {
    [self.folders removeObjectAtIndex:button.tag];
    [self reload];
}
- (void)forgetProject:(NSButton *)button {
    if (button.tag >= self.recentCount) return;
    self.recentCount--;
    [self.forgotten addObject:self.recent[button.tag].firstObject];
    [self.recent removeObjectAtIndex:button.tag];
    [self reload];
}

- (void)pick:(NSButton *)button {

    NSOpenPanel *picker = NSOpenPanel.openPanel;
    picker.message = self.text[@"extra"];
    picker.prompt = self.text[@"pick"];
    picker.canChooseDirectories = YES;
    picker.canChooseFiles = NO;
    picker.allowsMultipleSelection = YES;
    picker.canCreateDirectories = YES;
    [picker beginSheetModalForWindow:self.panel completionHandler:^(NSModalResponse result) {
        if (result != NSModalResponseOK) return;
        NSMutableArray *next = self.folders.mutableCopy;
        for (NSURL *url in picker.URLs) {
            NSString *path = url.URLByResolvingSymlinksInPath.path;
            if (!path.length || [next containsObject:path]) continue;
            [next addObject:path];
        }
        if (next.count > (NSUInteger)self.text[@"limit"].integerValue) {
            self.hint.textColor = self.theme.warning;
            self.hint.stringValue = self.text[@"tooMany"];
            return;
        }
        self.folders = next;
        [self reload];
        [self.foldersView.documentView scrollPoint:NSZeroPoint];
    }];
}

- (void)finish:(NSButton *)button {
    if (button == self.run && self.name && ![self.name.stringValue stringByTrimmingCharactersInSet:
            NSCharacterSet.whitespaceAndNewlineCharacterSet].length) {
        self.hint.textColor = self.theme.warning;
        self.hint.stringValue = self.text[@"required"];
        [self.panel makeFirstResponder:self.name];
        return;
    }
    [self.panel.sheetParent endSheet:self.panel returnCode:button == self.run ? NSModalResponseOK : NSModalResponseCancel];
}

- (void)show:(NSWindow *)host options:(NSDictionary *)options {
    self.host = host;
    self.text = options;
    self.recent = [[NSJSONSerialization JSONObjectWithData:[options[@"recent"] dataUsingEncoding:NSUTF8StringEncoding]
        options:0 error:nil] mutableCopy];
    self.mode = self.text[@"mode"];
    self.recentCount = self.text[@"recentCount"].integerValue;
    self.folders = [NSMutableArray array];
    if ([self.mode isEqual:@"selected"] || [self.mode isEqual:@"edit"]) {
        if ([self.mode isEqual:@"selected"]) self.mode = @"launch";
        NSArray *row = self.recent.firstObject;
        if (row.count >= 2) {
            self.selected = row.firstObject;
            self.folders = [[row subarrayWithRange:NSMakeRange(2,row.count-2)] mutableCopy];
        }
    }
    self.forgotten = [NSMutableArray array];
    self.theme = [[AUMSheetTheme alloc] initWithOptions:options];
    self.panel = [[NSPanel alloc] initWithContentRect:NSMakeRect(0,0,SheetWidth,360)
        styleMask:NSWindowStyleMaskTitled|NSWindowStyleMaskFullSizeContentView backing:NSBackingStoreBuffered defer:NO];
    self.panel.title = options[@"caption"];
    self.panel.titleVisibility = NSWindowTitleHidden;
    self.panel.titlebarAppearsTransparent = YES;
    self.panel.appearance = [NSAppearance appearanceNamed:self.theme.light ? NSAppearanceNameAqua : NSAppearanceNameDarkAqua];
    self.panel.hidesOnDeactivate = NO;
    self.panel.backgroundColor = self.theme.canvas;
    [self reload];
    [host beginSheet:self.panel completionHandler:^(NSModalResponse result) {
        NSArray *metadata = @[result == NSModalResponseOK ? self.mode : @"cancel", self.selected ?: @"",
            self.name.stringValue ?: @"", self.note.stringValue ?: @"", @(self.badge.indexOfSelectedItem).stringValue];
        NSArray *response = @[metadata, self.folders, self.forgotten];
        NSData *data = [NSJSONSerialization dataWithJSONObject:response options:0 error:nil];
        [NSNotificationCenter.defaultCenter postNotificationName:@"AIUsage.AgentChosen"
            object:[[NSString alloc] initWithData:data encoding:NSUTF8StringEncoding]];
        self.panel = nil;
    }];
}
@end
