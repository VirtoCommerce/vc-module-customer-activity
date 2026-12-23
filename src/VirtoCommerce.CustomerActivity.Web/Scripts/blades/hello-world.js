angular.module('VirtoCommerce.CustomerActivity')
    .controller('VirtoCommerce.CustomerActivity.helloWorldController', ['$scope', 'VirtoCommerce.CustomerActivity.webApi', function ($scope, api) {
        var blade = $scope.blade;
        blade.title = 'Customer Activity';

        blade.refresh = function () {
            api.get(function (data) {
                blade.title = 'customer-activity.blades.hello-world.title';
                blade.data = data.result;
                blade.isLoading = false;
            });
        };

        blade.refresh();
    }]);
