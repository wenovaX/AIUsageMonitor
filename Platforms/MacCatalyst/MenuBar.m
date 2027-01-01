// A macOS library loaded only by the Catalyst host. Keep AppKit out of the UIKit target.
#import <AppKit/AppKit.h>
#if MAC_PERSONAL
#import "ProjectSheet.m"
#import "AccountSheet.m"
#endif

static BOOL IsRefreshShortcut(NSEvent *event) {
    NSEventModifierFlags modifiers = event.modifierFlags & (NSEventModifierFlagCommand |
        NSEventModifierFlagOption | NSEventModifierFlagControl | NSEventModifierFlagShift);
    if (modifiers == NSEventModifierFlagCommand) {
        // Use the layout's Command mapping, including when a non-Latin input source is active.
        NSString *key = event.characters;
        return [key isEqualToString:@"r"] || [key isEqualToString:@"R"];
    }
    // Fn can set the Function flag. Match the logical F5 character so that
    // the hardware media key by itself keeps its normal system behavior.
    NSString *key = event.charactersIgnoringModifiers;
    return modifiers == 0 && key.length == 1 && [key characterAtIndex:0] == NSF5FunctionKey;
}

@interface AIUsageMenu : NSObject <NSWindowDelegate, NSMenuDelegate>
@property(nonatomic, strong) NSStatusItem *item;
@property(nonatomic, strong) id refreshMonitor;
@property(nonatomic) BOOL hideDockOnClose;
@property(nonatomic) BOOL dockHidden;
@property(nonatomic) BOOL menuOpen;
@property(nonatomic, weak) NSWindow *window;
@property(nonatomic, weak) id<NSWindowDelegate> original;
@property(nonatomic, copy) NSArray<NSString *> *lines;
@end

@implementation AIUsageMenu
- (instancetype)init {
    if ((self = [super init])) {
        _item = [NSStatusBar.systemStatusBar statusItemWithLength:NSSquareStatusItemLength];
        NSBundle *bundle = NSBundle.mainBundle;
        NSString *name = [bundle objectForInfoDictionaryKey:@"CFBundleDisplayName"] ?: @"AI Deck";
        NSURL *url = [bundle URLForResource:@"weave_menu" withExtension:@"png"];
        NSImage *icon = url ? [[NSImage alloc] initWithContentsOfURL:url] : nil;
        if (icon.isValid) {
            icon.size = NSMakeSize(18, 18);
            icon.template = YES;
            _item.button.image = icon;
        } else {
            _item.button.title = @"D";
        }
        _item.button.accessibilityLabel = name;
        _item.button.toolTip = name;
        _item.menu = [[NSMenu alloc] initWithTitle:name];
        _item.menu.autoenablesItems = NO;
        _item.menu.delegate = self;
        NSNotificationCenter *center = NSNotificationCenter.defaultCenter;
        [center addObserver:self selector:@selector(update:) name:@"AIUsage.Update" object:nil];
        [center addObserver:self selector:@selector(attach:) name:NSWindowDidBecomeMainNotification object:nil];
        [center addObserver:self selector:@selector(finishQuit:) name:@"AIUsage.Stopped" object:nil];
        [center addObserver:self selector:@selector(dockPreference:) name:@"AIUsage.HideDockOnClose" object:nil];
        [center addObserver:self selector:@selector(restoreDock:) name:NSApplicationWillUnhideNotification object:NSApp];
        [center addObserver:self selector:@selector(networkChanged:) name:@"AIUsage.NetworkChanged" object:nil];
        [center addObserver:self selector:@selector(show:) name:@"AIUsage.LoginVerified" object:nil];
#if MAC_PERSONAL
        [center addObserver:self selector:@selector(pickAccount:) name:@"AIUsage.PickAccount" object:nil];
        [center addObserver:self selector:@selector(agentProject:) name:@"AIUsage.AgentProject" object:nil];
        [center addObserver:self selector:@selector(chooseProject:) name:@"AIUsage.ChooseProject" object:nil];
#endif
        [self attach:nil];
    }
    return self;
}

- (void)attach:(NSNotification *)note {
    if (self.window) return;
    NSWindow *window = note.object ?: NSApp.mainWindow;
    // A background launch can already have a visible Catalyst window but no
    // main window. The first close must still hide the app before activation.
    if (!window) {
        for (NSWindow *candidate in NSApp.windows) {
            if (!candidate.isVisible || candidate.isSheet || !candidate.canBecomeMainWindow ||
                !(candidate.styleMask & NSWindowStyleMaskClosable)) continue;
            if (window) return; // Wait for activation if the choice is ambiguous.
            window = candidate;
        }
    }
    if (!window || window.isSheet || !window.canBecomeMainWindow ||
        !(window.styleMask & NSWindowStyleMaskClosable)) return;
    self.window = window;
    if (self.refreshMonitor) [NSEvent removeMonitor:self.refreshMonitor];
    __weak NSWindow *target = window;
    self.refreshMonitor = [NSEvent addLocalMonitorForEventsMatchingMask:NSEventMaskKeyDown handler:^NSEvent *(NSEvent *event) {
        NSWindow *host = target;
        if (!host.isKeyWindow || event.window != host || host.attachedSheet || NSApp.modalWindow) return event;
#if MAC_PERSONAL
        NSEventModifierFlags modifiers = event.modifierFlags & (NSEventModifierFlagCommand |
            NSEventModifierFlagOption | NSEventModifierFlagControl | NSEventModifierFlagShift);
        if (modifiers == (NSEventModifierFlagCommand | NSEventModifierFlagShift) &&
            [event.characters.lowercaseString isEqualToString:@"t"]) {
            if (!event.isARepeat)
                [NSNotificationCenter.defaultCenter postNotificationName:@"AIUsage.TerminalShortcut" object:nil];
            return nil;
        }
#endif
        if (!IsRefreshShortcut(event)) return event;
        if (!event.isARepeat)
            [NSNotificationCenter.defaultCenter postNotificationName:@"AIUsage.RefreshShortcut" object:nil];
        return nil;
    }];
    [NSNotificationCenter.defaultCenter addObserver:self selector:@selector(dismissPopups:)
        name:NSWindowDidResignKeyNotification object:window];
    self.original = window.delegate;
    window.delegate = self;
}

#if MAC_PERSONAL
- (void)pickAccount:(NSNotification *)note {
    NSWindow *host = self.window;
    NSDictionary *options = [NSJSONSerialization JSONObjectWithData:[note.object dataUsingEncoding:NSUTF8StringEncoding]
        options:0 error:nil];
    if (!host || host.attachedSheet || NSApp.modalWindow || !options) {
        [NSNotificationCenter.defaultCenter postNotificationName:@"AIUsage.AccountChosen" object:nil];
        return;
    }
    [[[AUMAccountSheet alloc] init] show:host options:options];
}

- (void)agentProject:(NSNotification *)note {
    NSWindow *host = self.window;
    NSDictionary *options = [NSJSONSerialization JSONObjectWithData:[note.object dataUsingEncoding:NSUTF8StringEncoding]
        options:0 error:nil];
    if (!host || host.attachedSheet || NSApp.modalWindow || !options) {
        [NSNotificationCenter.defaultCenter postNotificationName:@"AIUsage.AgentChosen" object:nil];
        return;
    }
    [[[AUMProjectSheet alloc] init] show:host options:options];
}

- (void)chooseProject:(NSNotification *)note {
    NSWindow *host = self.window;
    NSArray<NSString *> *labels = note.object;
    NSNotificationCenter *center = NSNotificationCenter.defaultCenter;
    if (!host || host.attachedSheet || NSApp.modalWindow || labels.count != 2) {
        [center postNotificationName:@"AIUsage.ProjectChosen" object:@""];
        return;
    }
    NSOpenPanel *panel = NSOpenPanel.openPanel;
    panel.message = labels[0];
    panel.prompt = labels[1];
    panel.canChooseDirectories = YES;
    panel.canChooseFiles = NO;
    panel.allowsMultipleSelection = NO;
    panel.canCreateDirectories = YES;
    panel.resolvesAliases = YES;
    [panel beginSheetModalForWindow:host completionHandler:^(NSModalResponse response) {
        NSString *path = response == NSModalResponseOK ? (panel.URL.path ?: @"") : nil;
        [center postNotificationName:@"AIUsage.ProjectChosen" object:path];
    }];
}
#endif

// Forward Catalyst's existing window delegate callbacks except for closing the primary window.
- (BOOL)respondsToSelector:(SEL)selector {
    return [super respondsToSelector:selector] || [self.original respondsToSelector:selector];
}
- (id)forwardingTargetForSelector:(SEL)selector {
    return [self.original respondsToSelector:selector] ? self.original : [super forwardingTargetForSelector:selector];
}
- (BOOL)windowShouldClose:(NSWindow *)sender {
    if (sender != self.window || !self.item.visible) return YES;
    [NSApp hide:nil];
    if (self.hideDockOnClose && NSApp.activationPolicy == NSApplicationActivationPolicyRegular)
        self.dockHidden = [NSApp setActivationPolicy:NSApplicationActivationPolicyAccessory];
    return NO;
}

- (void)dismissPopups:(NSNotification *)note {
    [NSNotificationCenter.defaultCenter postNotificationName:@"AIUsage.DismissPopups" object:nil];
}

- (void)dockPreference:(NSNotification *)note {
    self.hideDockOnClose = [note.object boolValue];
}
- (void)restoreDock:(NSNotification *)note {
    if (self.dockHidden && [NSApp setActivationPolicy:NSApplicationActivationPolicyRegular])
        self.dockHidden = NO;
}

- (void)update:(NSNotification *)note {
    self.lines = note.object;
    [self attach:nil];
}

- (void)menuWillOpen:(NSMenu *)menu { self.menuOpen = YES; }
- (void)menuDidClose:(NSMenu *)menu { self.menuOpen = NO; }
- (void)networkChanged:(NSNotification *)note {
    if (self.menuOpen) [self menuNeedsUpdate:self.item.menu];
}

- (void)menuNeedsUpdate:(NSMenu *)menu {
    [self dismissPopups:nil];
    [NSNotificationCenter.defaultCenter postNotificationName:@"AIUsage.MenuOpening" object:nil];
    [menu removeAllItems];
    if (self.lines.count < 4) return;
    NSFont *font = [NSFont monospacedDigitSystemFontOfSize:13 weight:NSFontWeightRegular];
    NSFont *valueFont = [NSFont monospacedDigitSystemFontOfSize:13 weight:NSFontWeightSemibold];
    CGFloat columnWidths[] = { 62, 114, 44 };
    for (NSString *line in self.lines) {
        if (![line hasPrefix:@"="]) continue;
        NSArray *cells = [[line substringFromIndex:1] componentsSeparatedByString:@"\t"];
        if (cells.count != 3) continue;
        for (NSUInteger column = 0; column < 3; column++) {
            CGFloat width = [cells[column] sizeWithAttributes:@{NSFontAttributeName:column == 1 ? font : valueFont}].width;
            columnWidths[column] = MAX(columnWidths[column], ceil(width));
        }
    }
    CGFloat middle = columnWidths[0] + 16;
    CGFloat end = middle + columnWidths[1] + 18 + columnWidths[2];
    NSMutableParagraphStyle *columns = [[NSMutableParagraphStyle alloc] init];
    columns.tabStops = @[
        [[NSTextTab alloc] initWithTextAlignment:NSTextAlignmentLeft location:middle options:@{}],
        [[NSTextTab alloc] initWithTextAlignment:NSTextAlignmentRight location:end options:@{}]
    ];
    SEL actions[] = {@selector(show:), @selector(refresh:), @selector(toggle:), @selector(quit:)};
    for (NSUInteger i = 4; i < self.lines.count; i++) {
        NSString *line = self.lines[i];
        if (!line.length) {
            [menu addItem:NSMenuItem.separatorItem];
            continue;
        }
        BOOL heading = [line hasPrefix:@"#"];
        NSMenuItem *row = [menu addItemWithTitle:@"" action:@selector(show:) keyEquivalent:@""];
        row.target = self;
        if ([line hasPrefix:@"="]) {
            NSString *text = [line substringFromIndex:1];
            NSMutableAttributedString *usage = [[NSMutableAttributedString alloc] initWithString:text
                attributes:@{NSParagraphStyleAttributeName:columns, NSFontAttributeName:font,
                             NSForegroundColorAttributeName:NSColor.secondaryLabelColor}];
            NSRange first = [text rangeOfString:@"\t"];
            NSRange last = [text rangeOfString:@"\t" options:NSBackwardsSearch];
            if (first.location < last.location) {
                NSDictionary *emphasis = @{NSFontAttributeName:valueFont, NSForegroundColorAttributeName:NSColor.labelColor};
                [usage addAttributes:emphasis range:NSMakeRange(0, first.location)];
                [usage addAttributes:emphasis range:NSMakeRange(NSMaxRange(last), text.length - NSMaxRange(last))];
            }
            row.attributedTitle = usage;
            continue;
        }
        row.attributedTitle = [[NSAttributedString alloc] initWithString:[line substringFromIndex:1]
            attributes:@{NSFontAttributeName:heading ? [NSFont boldSystemFontOfSize:13] : [NSFont menuFontOfSize:13],
                         NSForegroundColorAttributeName:heading ? NSColor.labelColor : NSColor.secondaryLabelColor}];
    }
    [menu addItem:NSMenuItem.separatorItem];
    for (NSUInteger i = 0; i < 4; i++) {
        if (i == 3) [menu addItem:NSMenuItem.separatorItem];
        NSString *label = self.lines[i];
        NSMenuItem *action = [menu addItemWithTitle:(i == 1 || i == 2) ? [label substringFromIndex:1] : label action:actions[i] keyEquivalent:@""];
        if (i == 1) action.enabled = [label hasPrefix:@"+"];
        if (i == 2) action.state = [label hasPrefix:@"+"] ? NSControlStateValueOn : NSControlStateValueOff;
        action.target = self;
    }
}

- (void)show:(id)sender {
    [self restoreDock:nil];
    [NSApp unhide:nil];
    [self.window deminiaturize:nil];
    [self.window makeKeyAndOrderFront:nil];
    [NSApp activateIgnoringOtherApps:YES];
}
- (void)refresh:(id)sender {
    [NSNotificationCenter.defaultCenter postNotificationName:@"AIUsage.Refresh" object:nil];
}
- (void)toggle:(id)sender {
    [NSNotificationCenter.defaultCenter postNotificationName:@"AIUsage.Toggle" object:nil];
}
- (void)finishQuit:(NSNotification *)note {
    // AppKit termination runs a nested event loop. Leave the managed dispatch queue first.
    self.window.delegate = self.original;
    [NSApp performSelector:@selector(terminate:) withObject:nil afterDelay:0.05];
}
- (void)quit:(id)sender {
    [NSNotificationCenter.defaultCenter postNotificationName:@"AIUsage.Quit" object:nil];
}
@end

static AIUsageMenu *menu;
__attribute__((constructor)) static void InstallMenu(void) {
    menu = [[AIUsageMenu alloc] init];
}
