import SwiftUI

extension View {
    @ViewBuilder func prominentButtonStyle() -> some View {
        if #available(iOS 26, *) {
            buttonStyle(.glassProminent)
        } else {
            buttonStyle(.borderedProminent)
        }
    }

    @ViewBuilder func badgeBackground() -> some View {
        if #available(iOS 26, *) {
            glassEffect()
        } else {
            background(.ultraThinMaterial, in: Capsule())
        }
    }

    /// A bottom bar over a scrolling list: rows scroll under a blurred edge instead of
    /// showing through the bar's text.
    @ViewBuilder func bottomBar<Bar: View>(@ViewBuilder _ bar: () -> Bar) -> some View {
        if #available(iOS 26, *) {
            safeAreaBar(edge: .bottom, content: bar)
                .scrollEdgeEffectStyle(.hard, for: .bottom)
        } else {
            safeAreaInset(edge: .bottom) {
                bar().frame(maxWidth: .infinity).background(.bar)
            }
        }
    }

    @ViewBuilder func minimizesTabBarOnScroll() -> some View {
        if #available(iOS 26, *) {
            tabBarMinimizeBehavior(.onScrollDown)
        } else {
            self
        }
    }

    @ViewBuilder func navigationTitle(_ title: String, subtitle: String) -> some View {
        if #available(iOS 26, *) {
            navigationTitle(title).navigationSubtitle(subtitle)
        } else {
            navigationTitle("\(title) · \(subtitle)")
        }
    }
}

extension ToolbarContent {
    @ToolbarContentBuilder func withoutSharedBackground() -> some ToolbarContent {
        if #available(iOS 26, *) {
            sharedBackgroundVisibility(.hidden)
        } else {
            self
        }
    }
}
