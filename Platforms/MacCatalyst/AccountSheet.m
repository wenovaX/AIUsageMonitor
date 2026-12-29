// Included after ProjectSheet.m by the personal Mac AppKit bridge.
static const CGFloat PickerInset = 22, PickerGap = 10, PickerRow = 132, PickerHeader = 124;

static NSDictionary *CardType(CGFloat size, CGFloat weight, NSColor *ink) {
    return @{ NSFontAttributeName:[NSFont systemFontOfSize:size weight:weight], NSForegroundColorAttributeName:ink };
}

static void CardText(NSString *value, NSRect rect, NSDictionary *type, NSTextAlignment align) {
    NSMutableParagraphStyle *style = [NSMutableParagraphStyle new];
    style.alignment = align;
    style.lineBreakMode = NSLineBreakByTruncatingMiddle;
    NSMutableDictionary *attributes = type.mutableCopy;
    attributes[NSParagraphStyleAttributeName] = style;
    [value drawInRect:rect withAttributes:attributes];
}

@interface AUMCardGrid : NSView
@end
@implementation AUMCardGrid
- (BOOL)isFlipped { return YES; }
@end

@interface AUMAccountCard : AUMProjectButton
@property(strong) NSDictionary *row;
@property(strong) NSColor *track;
@property BOOL focused;
@end

@implementation AUMAccountCard
- (BOOL)isFlipped { return NO; }
- (void)drawRect:(NSRect)dirty {
    AUMSheetTheme *t = self.theme;
    NSDictionary *row = self.row;
    BOOL pressed = self.cell.isHighlighted, hot = self.enabled && (self.hovered || self.focused || pressed);
    CGFloat w = self.bounds.size.width, h = self.bounds.size.height;
    NSBezierPath *card = RoundRect(NSInsetRect(self.bounds,1,1),15);
    NSColor *start = Blend(t.surface,t.accent,pressed?.22:hot?.16:t.light?.055:.075);
    NSGradient *wash = [[NSGradient alloc] initWithStartingColor:start endingColor:t.surface];
    [wash drawInBezierPath:card angle:-25];
    Edge(card,hot ? Alpha(t.accent,.88) : Blend(t.outline,t.accent,.13));
    if (hot) Edge(RoundRect(NSInsetRect(self.bounds,2,2),14), Alpha(t.accent,.24));

    Enamel(t,NSMakeRect(14,h-43,30,30),10,hot);
    AgentMark(t,NSMakePoint(29,h-28),8);
    NSDictionary *planType = CardType(11.5,NSFontWeightSemibold,Palette(row,@"PlanText"));
    CGFloat badge = MIN(105,ceil([row[@"Plan"] sizeWithAttributes:planType].width)+17);
    NSRect pill = NSMakeRect(w-badge-14,h-37,badge,21);
    [Palette(row,@"PlanSurface") setFill]; [RoundRect(pill,7) fill];
    CardText(row[@"Plan"],NSInsetRect(pill,5,3),planType,NSTextAlignmentCenter);
    CardText(row[@"Provider"],NSMakeRect(53,h-36,w-badge-74,17),
        CardType(13,NSFontWeightSemibold,t.accent),NSTextAlignmentLeft);
    NSString *name = row[@"Name"], *email = row[@"Email"];
    BOOL subtitle = email.length && ![name isEqualToString:email];
    CardText(name,NSMakeRect(15,h-68,w-30,21),CardType(15,NSFontWeightSemibold,t.title),NSTextAlignmentLeft);
    if (subtitle)
        CardText(email,NSMakeRect(15,h-85,w-30,16),CardType(12,NSFontWeightRegular,t.body),NSTextAlignmentLeft);
    if ([row[@"Status"] length]) {
        CardText(row[@"Status"],NSMakeRect(15,13,w-30,18),CardType(13,NSFontWeightMedium,t.body),NSTextAlignmentLeft);
        return;
    }

    NSArray *meters = row[@"Meters"];
    CGFloat width = meters.count == 2 ? floor((w-44)/2) : w-30;
    for (NSUInteger i=0; i<meters.count; i++) {
        NSDictionary *meter = meters[i];
        CGFloat x = 15+i*(width+14);
        NSString *value = meter[@"Remaining"], *period = meter[@"Period"], *time = meter[@"Time"];
        NSColor *ink = Palette(meter,@"Ink");
        NSDictionary *valueStyle = CardType(12,NSFontWeightBold,t.title);
        NSDictionary *periodStyle = CardType(11.5,NSFontWeightSemibold,t.body);
        CGFloat v = ceil([value sizeWithAttributes:valueStyle].width);
        CGFloat p = MIN(width*.36,ceil([period sizeWithAttributes:periodStyle].width));
        CardText(period,NSMakeRect(x,20,p+1,16),periodStyle,NSTextAlignmentLeft);
        CardText(time,NSMakeRect(x+p+6,20,width-p-v-10,16),CardType(11.5,NSFontWeightRegular,t.muted),NSTextAlignmentLeft);
        CardText(value,NSMakeRect(x+width-v-1,20,v+1,16),valueStyle,NSTextAlignmentRight);
        CGFloat fraction = [meter[@"Fraction"] doubleValue];
        NSRect bar = NSMakeRect(x,13,width,4);
        [self.track setFill]; [RoundRect(bar,2) fill];
        if (fraction>0) {
            bar.size.width = MAX(4,width*fraction);
            [ink setFill]; [RoundRect(bar,2) fill];
        } else if (fraction==0) {
            [ink setFill]; [RoundRect(NSMakeRect(x,13,4,4),2) fill];
        }
    }
}
@end

@interface AUMPickerCanvas : NSView
@property(strong) AUMSheetTheme *theme;
@property(strong) NSColor *secondary;
@end
@implementation AUMPickerCanvas
- (void)drawRect:(NSRect)dirty {
    NSRect r=self.bounds;
    AUMSheetTheme *t=self.theme;
    [t.canvas setFill]; NSRectFill(r);
    Glow(Alpha(t.accent,.13),NSMakePoint(50,NSMaxY(r)),420);
    Glow(Alpha(self.secondary,.13),NSMakePoint(NSMaxX(r)-55,NSMaxY(r)+40),330);
    CGFloat y = NSMaxY(r)-39;
    NSBezierPath *medallion=RoundRect(NSMakeRect(PickerInset,y-19,38,38),12);
    [[[NSGradient alloc] initWithStartingColor:t.start endingColor:self.secondary] drawInBezierPath:medallion angle:32];
    Edge(medallion,Alpha(t.spark,.4));
    [t.ink setFill];
    [[NSBezierPath bezierPathWithOvalInRect:NSMakeRect(35,y+1,10,10)] fill];
    [RoundRect(NSMakeRect(31,y-10,18,8),4) fill];
    Spark(NSMakePoint(50,y+5),4,t.spark);
}
@end

@interface AUMAccountSheet : NSObject <NSSearchFieldDelegate>
@property(strong) NSPanel *panel;
@property(strong) NSSearchField *search;
@property(strong) NSSegmentedControl *filter;
@property(strong) NSScrollView *list;
@property(strong) NSTextField *count;
@property(strong) NSArray<NSDictionary *> *rows;
@property(strong) NSArray<NSString *> *terms;
@property(strong) NSArray<AUMAccountCard *> *cards;
@property(strong) NSArray<AUMSheetTheme *> *themes;
@property(strong) NSDictionary *text;
@property NSInteger cursor, columns;
@property BOOL ending;
@end

@implementation AUMAccountSheet
- (void)finish:(NSButton *)sender {
    if (self.ending || !self.panel.sheetParent) return;
    self.ending=YES;
    [self.panel.sheetParent endSheet:self.panel returnCode:sender.tag+1];
}

- (void)reset:(id)sender {
    self.filter.selectedSegment=0;
    self.search.stringValue=@"";
    [self rebuild:nil];
    [self.panel makeFirstResponder:self.search];
}

- (void)controlTextDidChange:(NSNotification *)note { [self rebuild:nil]; }

- (void)rebuild:(id)sender {
    NSArray *words=[self.search.stringValue componentsSeparatedByCharactersInSet:NSCharacterSet.whitespaceAndNewlineCharacterSet];
    NSInteger category=self.filter.selectedSegment;
    NSMutableArray *matches=[NSMutableArray array];
    for (NSUInteger i=0;i<self.rows.count;i++) {
        NSDictionary *row=self.rows[i];
        BOOL codex=[row[@"Provider"] isEqual:@"Codex"];
        if ((category==1 && !codex) || (category==2 && codex)) continue;
        BOOL matchesAll=YES;
        for (NSString *word in words)
            if (word.length && ![self.terms[i] localizedStandardContainsString:word]) { matchesAll=NO; break; }
        if (matchesAll) [matches addObject:@(i)];
    }
    self.count.stringValue=[NSString stringWithFormat:@"%lu / %lu",(unsigned long)matches.count,(unsigned long)self.rows.count];
    NSSize size=self.list.contentSize;
    self.columns=size.width>=636 ? 2:1;
    CGFloat width=floor((size.width-(self.columns-1)*PickerGap)/self.columns);
    NSInteger lines=(matches.count+self.columns-1)/self.columns;
    CGFloat height=MAX(size.height,lines*PickerRow-PickerGap);
    NSView *grid=[[AUMCardGrid alloc] initWithFrame:NSMakeRect(0,0,size.width,height)];
    NSMutableArray *visible=[NSMutableArray array];
    NSColor *track=Palette(self.text,@"GaugeTrack");
    for (NSNumber *key in matches) {
        NSInteger i=key.integerValue, pos=visible.count;
        NSDictionary *row=self.rows[i];
        AUMAccountCard *card=[[AUMAccountCard alloc] initWithFrame:NSMakeRect(
            (pos%self.columns)*(width+PickerGap),(pos/self.columns)*PickerRow,width,PickerRow-PickerGap)];
        card.row=row;
        card.theme=self.themes[[row[@"Provider"] isEqual:@"Codex"] ? 0:1];
        card.track=track;
        card.tag=i;
        card.bordered=NO;
        card.title=@"";
        card.target=self;
        card.action=@selector(finish:);
        card.enabled=![row[@"Busy"] boolValue];
        card.identifier=[NSString stringWithFormat:@"AccountCard-%ld",(long)i];
        NSMutableArray *parts=[NSMutableArray arrayWithObjects:row[@"Provider"],row[@"Plan"],row[@"Name"],nil];
        if ([row[@"Email"] length] && ![row[@"Email"] isEqual:row[@"Name"]]) [parts addObject:row[@"Email"]];
        if ([row[@"Status"] length]) [parts addObject:row[@"Status"]];
        else for (NSDictionary *m in row[@"Meters"])
            [parts addObject:[NSString stringWithFormat:@"%@  %@  %@",m[@"Period"],m[@"Time"],m[@"Remaining"]]];
        card.accessibilityLabel=[parts componentsJoinedByString:@", "];
        card.toolTip=[parts componentsJoinedByString:@"\n"];
        [grid addSubview:card];
        [visible addObject:card];
    }
    if (!matches.count) {
        NSView *empty=[[NSView alloc] initWithFrame:grid.bounds];
        [grid addSubview:empty];
        Label(empty,self.text[@"empty"],NSMakeRect(4,height/2+8,size.width-8,24),15,YES,
            self.themes.firstObject.body).alignment=NSTextAlignmentCenter;
        AUMProjectButton *clear=[[AUMProjectButton alloc] initWithFrame:NSMakeRect((size.width-156)/2,height/2-44,156,34)];
        clear.theme=self.themes.firstObject;clear.style=AUMSecondary;clear.bordered=NO;
        clear.title=self.text[@"clear"];clear.action=@selector(reset:);clear.target=self;
        [empty addSubview:clear];
    }
    self.cards=visible;
    self.cursor=-1;
    self.list.documentView=grid;
    [grid scrollPoint:NSZeroPoint];
    [self.panel recalculateKeyViewLoop];
}

- (BOOL)control:(NSControl *)control textView:(NSTextView *)editor doCommandBySelector:(SEL)command {
    if (editor.hasMarkedText) return NO;
    if (command==@selector(insertNewline:)) {
        NSInteger index=self.cursor;
        if (index<0 && self.cards.count==1) index=0;
        if (index>=0 && self.cards[index].enabled) [self finish:self.cards[index]];
        return YES;
    }
    if (command!=@selector(moveDown:) && command!=@selector(moveUp:)) return NO;
    NSInteger direction=command==@selector(moveDown:) ? 1:-1;
    NSInteger pos=self.cursor<0 ? (direction>0 ? 0 : self.cards.count-1) : self.cursor+direction;
    while (pos>=0 && pos<(NSInteger)self.cards.count && !self.cards[pos].enabled) pos+=direction;
    if (pos>=0 && pos<(NSInteger)self.cards.count) {
        if (self.cursor>=0) {
            self.cards[self.cursor].focused=NO;
            self.cards[self.cursor].needsDisplay=YES;
        }
        self.cursor=pos;
        AUMAccountCard *card=self.cards[pos];
        card.focused=YES;card.needsDisplay=YES;
        [card scrollRectToVisible:card.bounds];
    }
    return YES;
}

- (void)show:(NSWindow *)host options:(NSDictionary *)options {
    self.text=options;
    self.rows=[NSJSONSerialization JSONObjectWithData:[options[@"rows"] dataUsingEncoding:NSUTF8StringEncoding]
        options:0 error:nil];
    NSMutableArray *terms=[NSMutableArray array];
    for (NSDictionary *row in self.rows)
        [terms addObject:[@[row[@"Provider"],row[@"Name"],row[@"Email"],row[@"Plan"],
            [row[@"Provider"] isEqual:@"Antigravity"] ? @"agy":@""] componentsJoinedByString:@" "]];
    self.terms=terms;
    NSMutableDictionary *colors=options.mutableCopy;
    colors[@"codex"]=@"1";
    AUMSheetTheme *t=[[AUMSheetTheme alloc] initWithOptions:colors];
    colors[@"codex"]=@"0";
    AUMSheetTheme *agy=[[AUMSheetTheme alloc] initWithOptions:colors];
    self.themes=@[t,agy];

    CGFloat width=MIN(730,NSWidth(host.contentLayoutRect)-24);
    // Fit whole rows initially, including in the smallest Catalyst window.
    CGFloat available=NSHeight(host.contentLayoutRect)-28;
    CGFloat capacity=MAX(1, floor((available-PickerHeader-10)/PickerRow));
    CGFloat visible=MIN(MIN(4,capacity),ceil(self.rows.count/2.0));
    CGFloat height=MIN(available,PickerHeader+visible*PickerRow+10);
    NSRect frame=NSMakeRect(0,0,width,height);
    self.panel=[[NSPanel alloc] initWithContentRect:frame styleMask:NSWindowStyleMaskTitled|NSWindowStyleMaskFullSizeContentView
        backing:NSBackingStoreBuffered defer:NO];
    self.panel.title=options[@"title"];
    self.panel.titleVisibility=NSWindowTitleHidden;
    self.panel.titlebarAppearsTransparent=YES;
    self.panel.appearance=[NSAppearance appearanceNamed:t.light ? NSAppearanceNameAqua : NSAppearanceNameDarkAqua];
    self.panel.hidesOnDeactivate=NO;
    AUMPickerCanvas *body=[[AUMPickerCanvas alloc] initWithFrame:frame];
    body.theme=t;body.secondary=agy.end;
    self.panel.contentView=body;
    Label(body,options[@"title"],NSMakeRect(72,height-42,width-210,25),19,YES,t.title);
    Label(body,options[@"context"],NSMakeRect(73,height-61,width-210,18),13,NO,t.body);
    self.count=Label(body,@"",NSMakeRect(width-156,height-50,88,20),14,YES,t.body);
    self.count.alignment=NSTextAlignmentRight;
    AUMProjectButton *close=[[AUMProjectButton alloc] initWithFrame:NSMakeRect(width-PickerInset-30,height-54,30,30)];
    close.style=AUMClose;close.theme=t;close.symbol=@"x";close.bordered=NO;close.tag=-1;
    close.title=@"";close.accessibilityLabel=options[@"cancel"];close.keyEquivalent=@"\033";
    close.target=self;close.action=@selector(finish:);
    [body addSubview:close];

    CGFloat filters=286;
    self.search=[[NSSearchField alloc] initWithFrame:NSMakeRect(PickerInset,height-105,width-2*PickerInset-filters-12,30)];
    self.search.placeholderString=options[@"search"];
    self.search.accessibilityLabel=options[@"search"];
    self.search.controlSize=NSControlSizeLarge;
    self.search.sendsSearchStringImmediately=YES;
    self.search.delegate=self;
    [body addSubview:self.search];
    self.filter=[NSSegmentedControl segmentedControlWithLabels:@[options[@"all"],@"Codex",@"Antigravity"]
        trackingMode:NSSegmentSwitchTrackingSelectOne target:self action:@selector(rebuild:)];
    self.filter.segmentStyle=NSSegmentStyleRounded;
    self.filter.controlSize=NSControlSizeLarge;
    self.filter.selectedSegment=0;
    self.filter.frame=NSMakeRect(width-PickerInset-filters,height-105,filters,30);
    [body addSubview:self.filter];
    self.list=[[NSScrollView alloc] initWithFrame:NSMakeRect(PickerInset,20,width-2*PickerInset,height-PickerHeader-20)];
    self.list.hasVerticalScroller=YES;
    self.list.autohidesScrollers=YES;
    self.list.drawsBackground=NO;
    [body addSubview:self.list];
    [self rebuild:nil];
    self.panel.initialFirstResponder=self.search;
    [host beginSheet:self.panel completionHandler:^(NSModalResponse result) {
        NSString *index=result>0 ? @(result-1).stringValue : nil;
        self.panel=nil;
        dispatch_async(dispatch_get_main_queue(), ^{
            [NSNotificationCenter.defaultCenter postNotificationName:@"AIUsage.AccountChosen" object:index];
        });
    }];
}
@end
