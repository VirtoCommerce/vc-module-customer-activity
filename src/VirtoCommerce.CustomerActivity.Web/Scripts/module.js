// Call this to register your module to main application
var moduleName = 'VirtoCommerce.CustomerActivity';

if (AppDependencies !== undefined) {
    AppDependencies.push(moduleName);
}

angular.module(moduleName, [])
    .config(['$stateProvider',
        function ($stateProvider) {
            $stateProvider
                .state('workspace.CustomerActivityState', {
                    url: '/customer-activity',
                    templateUrl: '$(Platform)/Scripts/common/templates/home.tpl.html',
                    controller: [
                        'platformWebApp.bladeNavigationService',
                        function (bladeNavigationService) {
                            var newBlade = {
                                id: 'blade1',
                                controller: 'VirtoCommerce.CustomerActivity.helloWorldController',
                                template: 'Modules/$(VirtoCommerce.CustomerActivity)/Scripts/blades/hello-world.html',
                                isClosingDisabled: true,
                            };
                            bladeNavigationService.showBlade(newBlade);
                        }
                    ]
                });
        }
    ])
    .run(['platformWebApp.mainMenuService', '$state',
        function (mainMenuService, $state) {
            //Register module in main menu
            var menuItem = {
                path: 'browse/customer-activity',
                icon: 'fa fa-cube',
                title: 'Customer Activity',
                priority: 100,
                action: function () { $state.go('workspace.CustomerActivityState'); },
                permission: 'customer-activity:access',
            };
            mainMenuService.addMenuItem(menuItem);
        }
    ]);
